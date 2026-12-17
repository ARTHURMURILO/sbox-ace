// Projectile flight pure model (Damage-owned, task-44), ported from ACE
// ACE_CalcBulletFlight in lua/acf/server/sv_acfballistics.lua (MIT License,
// Copyright (c) 2022 Mr Marty):
//   Drag = dir * min((DragCoef*|v|^2/DragDiv)*dt, 0.9*|v|)   [DragDiv = 40]
//   NextPos = Pos + Flight*dt*VelScale                       [VelScale = 1]
//   Flight += Accel*dt - Drag                                [Accel=(0,0,-600) in/s^2]
// Position integrates the PRE-update velocity exactly as ACE does.
// Units: positions Source inches, velocities in/s, gravity in/s^2.
using System;

public sealed class AceProjectileFlightState
{
	public double PosXIn;
	public double PosYIn;
	public double PosZIn;
	public double VelXInPerSec;
	public double VelYInPerSec;
	public double VelZInPerSec;
	public double Time;

	public double SpeedInPerSec
	{
		get { return Math.Sqrt(VelXInPerSec * VelXInPerSec + VelYInPerSec * VelYInPerSec + VelZInPerSec * VelZInPerSec); }
	}

	/// <summary>Advances one ACE ballistics step (drag clamp 90% of speed per step).</summary>
	public void Step(double dt, double dragCoef, double gravityInPerSec2)
	{
		if (dt <= 0.0) return;

		double len = SpeedInPerSec;
		double dragX = 0.0;
		double dragY = 0.0;
		double dragZ = 0.0;
		if (len > 0.0 && dragCoef > 0.0)
		{
			double dragMag = dragCoef * len * len / AceDamageConstants.DragDiv;
			double clamped = Math.Min(dragMag * dt, len * 0.9);
			dragX = (VelXInPerSec / len) * clamped;
			dragY = (VelYInPerSec / len) * clamped;
			dragZ = (VelZInPerSec / len) * clamped;
		}

		double nextX = PosXIn + VelXInPerSec * dt;
		double nextY = PosYIn + VelYInPerSec * dt;
		double nextZ = PosZIn + VelZInPerSec * dt;

		VelXInPerSec -= dragX;
		VelYInPerSec -= dragY;
		VelZInPerSec += -gravityInPerSec2 * dt - dragZ;

		PosXIn = nextX;
		PosYIn = nextY;
		PosZIn = nextZ;
		Time += dt;
	}
}

/// <summary>Drag coefficients computed at conversion time (ACE round files).</summary>
public static class AceProjectileDrag
{
	/// <summary>Carrier drag coefficient from converted round data.</summary>
	public static double DragCoefFor(AceDamageRoundData round)
	{
		return round != null ? round.DragCoef : 0.0;
	}

	/// <summary>HEAT slug drag coefficient from converted round data.</summary>
	public static double SlugDragCoefFor(AceDamageRoundData round)
	{
		return round != null ? round.SlugDragCoef : 0.0;
	}

	/// <summary>Second-charge (THEAT stage 2) slug drag coefficient.</summary>
	public static double SlugDragCoef2For(AceDamageRoundData round)
	{
		return round != null ? round.SlugDragCoef2 : 0.0;
	}
}
