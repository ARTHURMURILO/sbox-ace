// Deterministic-friendly random source for the damage model. ACE uses Lua's
// math.random() (MT19937) in math.random() form only; every armor resolution and
// ricochet decision consumes draws in a fixed order.
// Default constructor uses System.Random (server side); pass a scripted array to
// reproduce fixtures or to drive a seeded/networked RNG.
using System;

public sealed class AceDamageRandom
{
	Random _random;
	double[] _scripted;
	int _index;
	bool _fallbackToSeeded;

	// Number of NextUnit() calls made so far (the fixture generator records this).
	public int Draws;

	public AceDamageRandom()
	{
		_random = new Random();
	}

	public AceDamageRandom(int seed)
	{
		_random = new Random(seed);
	}

	public AceDamageRandom(double[] scriptedValues)
	{
		_scripted = scriptedValues;
	}

	/// <summary>
	/// Scripted draws with a seeded fallback: once the queue is exhausted, draws
	/// come from a fixed-seed System.Random instead of throwing. Runtime probes
	/// use this (blast/frag/spall consume variable draw counts); golden tests
	/// use the strict throwing constructor above.
	/// </summary>
	public AceDamageRandom(double[] scriptedValues, bool fallbackToSeeded)
	{
		_scripted = scriptedValues;
		_fallbackToSeeded = fallbackToSeeded;
	}

	public double NextUnit()
	{
		Draws = Draws + 1;

		if (_scripted != null)
		{
			if (_index < _scripted.Length)
			{
				double value = _scripted[_index];
				_index = _index + 1;
				return value;
			}
			if (!_fallbackToSeeded)
			{
				throw new InvalidOperationException("AceDamageRandom: scripted draw queue exhausted");
			}
			if (_random == null) _random = new Random(20261215);
			return _random.NextDouble();
		}

		if (_random == null)
		{
			throw new InvalidOperationException("AceDamageRandom: no random source configured");
		}
		return _random.NextDouble();
	}
}
