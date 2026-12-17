// Ammo crate capacity ported from ACE (ArmoredCombatExtended, MIT License,
// Copyright (c) 2022 Mr Marty): ACE_AmmoCapacity in
// lua/acf/shared/rounds/ace_roundfunctions.lua (menu version) and the identical
// formula in ENT:BuildAmmoCapacity (lua/entities/acf_ammo/init.lua).
// Dimensions and shell width/length are in Source inches; caliber in cm.
using System;

public sealed class AceAmmoCapacityResult
{
	public int Capacity;
	public bool TwoPieceUsed;
}

public static class AceAmmoCapacity
{
	/// <summary>
	/// Computes how many rounds of the given shell dimensions fit a crate.
	/// Two-piece storage is used only when it fits more, caliber is at least 5cm,
	/// the round allows it, and the gun is not a missile launcher (ACE rules).
	/// </summary>
	public static AceAmmoCapacityResult Compute(
		double dimXIn, double dimYIn, double dimZIn,
		double shellWidthIn, double shellLengthIn,
		double caliberCm, bool twoPieceWanted, bool isMissile)
	{
		AceAmmoCapacityResult result = new AceAmmoCapacityResult();
		result.Capacity = 0;
		result.TwoPieceUsed = false;
		if (dimXIn <= 0.0 || dimYIn <= 0.0 || dimZIn <= 0.0) return result;
		if (shellWidthIn <= 0.0 || shellLengthIn <= 0.0) return result;

		double cap1 = Math.Floor(dimXIn / shellLengthIn) * Math.Floor(dimYIn / shellWidthIn) * Math.Floor(dimZIn / shellWidthIn);
		double cap2 = Math.Floor(dimYIn / shellLengthIn) * Math.Floor(dimXIn / shellWidthIn) * Math.Floor(dimZIn / shellWidthIn);
		double cap3 = Math.Floor(dimZIn / shellLengthIn) * Math.Floor(dimXIn / shellWidthIn) * Math.Floor(dimYIn / shellWidthIn);

		double pieceCap1 = Math.Floor(dimXIn / (shellLengthIn / 2.0)) * Math.Floor(dimYIn / (shellWidthIn * 2.0)) * Math.Floor(dimZIn / shellWidthIn);
		double pieceCap2 = Math.Floor(dimYIn / (shellLengthIn / 2.0)) * Math.Floor(dimXIn / (shellWidthIn * 2.0)) * Math.Floor(dimZIn / shellWidthIn);
		double pieceCap3 = Math.Floor(dimZIn / (shellLengthIn / 2.0)) * Math.Floor(dimXIn / (shellWidthIn * 2.0)) * Math.Floor(dimYIn / shellWidthIn);

		double capacity = Math.Max(cap1, Math.Max(cap2, cap3));
		double pieceCapacity = Math.Max(pieceCap1, Math.Max(pieceCap2, pieceCap3));

		if (caliberCm >= 5.0 && !isMissile && pieceCapacity > capacity && twoPieceWanted)
		{
			capacity = pieceCapacity;
			result.TwoPieceUsed = true;
		}

		result.Capacity = (int)capacity;
		return result;
	}
}
