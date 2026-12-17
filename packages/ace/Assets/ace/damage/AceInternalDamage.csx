// Internal component damage pure model (Damage-owned, task-48).
// Crit damage formula is a documented slice reduction (ACE crit damage runs
// through entity ACF health pools in ACE_OnDamage handlers, not a portable
// closed form): Damage = (PenetrationEnergy/PenArea) * Multiplier * max(cos(angle), 0.1).
// The ammo cookoff configuration is ACE's GetCookoffConfig evaluated verbatim
// (lua/entities/acf_ammo/init.lua, MIT License, Copyright (c) 2022 Mr Marty),
// including GLua Lerp(t, from, to) argument order.
using System;

public sealed class AceInternalSnapshot
{
	public double Health;
	public double MaxHealth;
	public double DamageMultiplier = 1.0;
}

public sealed class AceInternalDamageResult
{
	public double Damage;
	public double HealthAfter;
	public bool Destroyed;
	public double DamageFrac;
}

public sealed class AceAmmoCookoffConfig
{
	public double SizeFactor;
	public double DurationS;
	public double BaseDelayS;
	public double MinDelayS;
	public int MaxRounds;
	public int MinRounds;
}

public static class AceInternalDamageModel
{
	/// <summary>Slice crit damage from penetration energy (ACE Kinetic units) over pen area.</summary>
	public static AceInternalDamageResult Apply(
		AceInternalSnapshot snapshot, double penEnergy, double penArea, double angleDeg)
	{
		AceInternalDamageResult result = new AceInternalDamageResult();
		if (snapshot == null) return result;

		double pen = penArea > 0.0 ? penEnergy / penArea : 0.0;
		double angleFactor = Math.Max(Math.Cos(angleDeg * Math.PI / 180.0), 0.1);
		double damage = pen * snapshot.DamageMultiplier * angleFactor;
		double healthAfter = Math.Max(snapshot.Health - damage, 0.0);

		result.Damage = damage;
		result.HealthAfter = healthAfter;
		result.Destroyed = healthAfter <= 0.0;
		result.DamageFrac = snapshot.MaxHealth > 0.0 ? damage / snapshot.MaxHealth : 0.0;
		return result;
	}

	static double Lerp(double t, double from, double to)
	{
		return from + (to - from) * t;
	}

	static double Clamp(double v, double lo, double hi)
	{
		return Math.Max(lo, Math.Min(v, hi));
	}

	/// <summary>ACE GetCookoffConfig verbatim (COOKOFF_MIN_DURATION = 0.45s).</summary>
	public static AceAmmoCookoffConfig ComputeCookoffConfig(
		double roundVolume, int ammoCount, int capacity, double severity, bool isMachineGun, bool isMissile)
	{
		AceAmmoCookoffConfig cfg = new AceAmmoCookoffConfig();
		double sizeFactor = Clamp(Math.Sqrt(Math.Max(roundVolume, 1.0)) / 15.0, 0.0, 1.0);
		double ammoFrac = Clamp(ammoCount / (double)Math.Max(capacity, 1), 0.0, 1.0);
		double severityScale = Clamp(severity / 0.2, 0.0, 1.0);

		double baseDuration = Lerp(sizeFactor, 2.2, 0.9);
		double duration = Lerp(severityScale, baseDuration, baseDuration * 0.6) * Lerp(ammoFrac, 0.7, 1.1);
		if (isMachineGun) duration *= 2.4;
		duration = Math.Max(duration, 0.45);

		double baseDelay = Lerp(sizeFactor, 0.35, 0.08);
		double minDelay = Lerp(sizeFactor, 0.1, 0.03);
		baseDelay = Lerp(severityScale, baseDelay, baseDelay * 0.6);
		minDelay = Lerp(severityScale, minDelay, minDelay * 0.6);
		if (isMachineGun)
		{
			baseDelay *= 0.75;
			minDelay *= 0.75;
		}

		double roundsScale = Lerp(sizeFactor, 0.08, 0.02);
		int maxRounds = (int)Clamp(Math.Ceiling(ammoCount * roundsScale), 4.0, 40.0);
		if (isMachineGun) maxRounds = (int)Clamp(Math.Ceiling(maxRounds * 4.0), 20.0, 220.0);
		int minRounds = (int)Clamp(Math.Ceiling(maxRounds * 0.35), 2.0, maxRounds);
		if (isMissile)
		{
			maxRounds = (int)Clamp(maxRounds, 1.0, 3.0);
			minRounds = (int)Clamp(Math.Ceiling(maxRounds * 0.4), 1.0, maxRounds);
		}

		cfg.SizeFactor = sizeFactor;
		cfg.DurationS = duration;
		cfg.BaseDelayS = baseDelay;
		cfg.MinDelayS = minDelay;
		cfg.MaxRounds = maxRounds;
		cfg.MinRounds = minRounds;
		return cfg;
	}

}

public sealed class AceCookoffSchedule
{
	public int PopCount;
	public double DurationS;
	public double[] Delays;
}

public static class AceCookoffScheduleModel
{
	/// <summary>
	/// ACE cook-off pop delays: delay_k = max(MinDelay, BaseDelay * exp(-4*T_k))
	/// with T_k = elapsed/duration clamped to [0,1] (acf_ammo Think).
	/// First pop is immediate (ACE CookoffNext = CookoffStart); Delays[i] is the
	/// wait AFTER pop i+1 (index 0 = wait before pop 2). Finale delay 0.03s and
	/// scale 0.4 are ACE constants applied by the runtime.
	/// </summary>
	public static AceCookoffSchedule ComputeSchedule(AceAmmoCookoffConfig cfg, int popCount, double durationJitter)
	{
		AceCookoffSchedule schedule = new AceCookoffSchedule();
		schedule.PopCount = Math.Max(popCount, 0);
		schedule.DurationS = cfg != null ? cfg.DurationS + durationJitter : 0.0;
		schedule.Delays = new double[schedule.PopCount];

		double span = Math.Max(schedule.DurationS, 0.01);
		double elapsed = 0.0;
		for (int i = 0; i < schedule.PopCount; i++)
		{
			double frac = Clamp01(elapsed / span);
			double delay = Math.Max(cfg.MinDelayS, cfg.BaseDelayS * Math.Exp(-4.0 * frac));
			schedule.Delays[i] = delay;
			elapsed += delay;
		}
		return schedule;
	}

	static double Clamp01(double v)
	{
		return Math.Max(0.0, Math.Min(v, 1.0));
	}

	/// <summary>Slice burn DoT tick damage: rate × intensity × dt (ACE Ignite equivalent).</summary>
	public static double BurnTickDamage(double ratePerSec, double intensity, double dt)
	{
		return ratePerSec * intensity * dt;
	}
}
