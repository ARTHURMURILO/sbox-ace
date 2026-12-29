using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.UI;

/// <summary>
/// ACE Menu tool (upstream acemenu spawn + link flow). The menu mirrors ACE:
/// Guns spawn guns, Missiles spawn the missile's preferred RACK, and Ammo picks
/// a round for Crate Config (procedural X:Y:Z crate, configured weapon, loadout,
/// and for missiles guidance/fuse). Weapons start without ammo and get it by
/// linking an ammo crate; the crate owns the ammo type/loadout.
///
/// Left-click spawns the selection. Right-click is the upstream select/link
/// action: RMB a gun/rack or crate to select it, RMB the other side to link;
/// hold Use while clicking the second entity to unlink; R clears the selection.
/// Fire, launch and reload are NOT driven by this tool: tool-spawned guns, racks
/// and crates carry Wirebox companions (WireAceGun / WireMissileRack /
/// WireAceAmmoCrate) when Wirebox is installed, and their wire inputs drive the
/// ACE runtime (see docs/reports/wire-spike.md).
///
/// All mutations run host-side: spawns go through AceSpawner, links through
/// AceAmmoLink. The settings sheet is AceArmorySheet (GMod-ACE-style file tree
/// on top + selected-item config on the bottom, in the stock S&box light tool
/// window); the compact armory HUD aim card lives in AceHudPanel. Armor
/// properties live only on the ACE Armor Properties tool, never here.
/// </summary>
[Icon( "sports_esports" )]
[Title( "ACE Menu" )]
[ClassName( "ace_combat" )]
[Group( "#tool.group.building" )]
public sealed class AceCombatTool : ToolMode, ICustomSettingsSheet
{
	[Property, Title( "Spawn kind (1=gun, 2=ammo crate, 3=missile rack, 4=engine, 5=gearbox, 6=fuel tank)" ), Range( 1, 6 ), Step( 1 )]
	public int SpawnKind { get; set; } = 1;

	[Property, Title( "Gun (Guns selection)" )]
	public string GunId { get; set; } = "100mmC";

	[Property, Title( "Ammo round (Ammo selection)" )]
	public string RoundType { get; set; } = "AP";

	[Property, Title( "Crate configured weapon (gun or missile id)" )]
	public string CrateWeaponId { get; set; } = "100mmC";

	[Property, Title( "Crate length (in)" ), Range( 5f, 250f ), Step( 0.5f )]
	public float CrateLengthIn { get; set; } = 10f;

	[Property, Title( "Crate width (in)" ), Range( 5f, 250f ), Step( 0.5f )]
	public float CrateWidthIn { get; set; } = 10f;

	[Property, Title( "Crate height (in)" ), Range( 5f, 250f ), Step( 0.5f )]
	public float CrateHeightIn { get; set; } = 10f;

	[Property, Title( "Missile ammo guidance" )]
	public string CrateGuidance { get; set; } = "Dumb";

	[Property, Title( "Missile ammo fuse" )]
	public string CrateFuse { get; set; } = "Contact";

	[Property, Title( "Crate fuse timer (s)" )]
	public float CrateFuseTimerSeconds { get; set; } = 10f;

	[Property, Title( "Crate fuse distance (in)" )]
	public float CrateFuseDistanceInches { get; set; } = 2000f;

	[Property, Title( "Crate fuse primer (s)" )]
	public float CrateFusePrimerSeconds { get; set; }

	[Property, Title( "Crate fuse altitude (in)" )]
	public float CrateFuseAltitudeInches { get; set; } = 5000f;

	[Property, Title( "Crate plunge depth (in)" )]
	public float CrateFusePlungeDepthInches { get; set; } = 50f;

	[Property, Title( "Crate plunge delay (s)" )]
	public float CrateFusePlungeDelaySeconds { get; set; } = 0.1f;

	[Property, Title( "Propellant length (cm)" ), Range( 1f, 200f ), Step( 1f )]
	public float PropLengthCm { get; set; } = 30f;

	[Property, Title( "Projectile length (cm)" ), Range( 1f, 200f ), Step( 1f )]
	public float ProjLengthCm { get; set; } = 60f;

	[Property, Title( "HE filler volume (cm3)" ), Range( 0f, 5000f ), Step( 1f )]
	public float FillerVolume { get; set; }

	[Property, Title( "Tracer" )]
	public bool TracerEnabled { get; set; }

	[Property, Title( "APHE fuse delay (s)" )]
	public float DetDelaySeconds { get; set; }

	[Property, Title( "HEAT crush cone angle (deg)" )]
	public float ConeAngleDeg { get; set; } = 45f;

	[Property, Title( "THEAT second cone angle (deg)" )]
	public float ConeAngle2Deg { get; set; } = 30f;

	[Property, Title( "THEAT HE allocation" )]
	public float HEAllocation { get; set; } = 0.5f;

	[Property, Title( "Subcaliber size multiplier" )]
	public float SubCaliberMult { get; set; }

	[Property, Title( "Missile (missile rack)" )]
	public string MissileId { get; set; } = "SPG-9 ASR";

	[Property, Title( "Missile rack (empty = missile preferred rack)" )]
	public string RackId { get; set; } = "";

	[Property, Title( "Engine (Engines selection)" )]
	public string EngineId { get; set; } = "1.4-B4";

	[Property, Title( "Gearbox (Gearboxes selection)" )]
	public string GearboxId { get; set; } = "4Gear-L-S";

	/// <summary>ACE Menu gearbox ratio sliders (AceGearboxTune CSV); empty = spec defaults.</summary>
	[Property, Title( "Gearbox tune (ACE Menu sliders; empty = defaults)" )]
	public string GearboxTuneCsv { get; set; } = "";

	[Property, Title( "Fuel tank length (in, 5-250)" )]
	public float FuelTankLengthIn { get; set; } = 10f;

	[Property, Title( "Fuel tank width (in, 5-250)" )]
	public float FuelTankWidthIn { get; set; } = 10f;

	[Property, Title( "Fuel tank height (in, 5-250)" )]
	public float FuelTankHeightIn { get; set; } = 10f;

	[Property, Title( "Fuel tank fuel type (Petrol / Diesel / Electric)" )]
	public string FuelTankFuelType { get; set; } = "Petrol";

	SelectionPoint _aim;
	AceGun _aimedGun;
	AceAmmoCrate _aimedCrate;
	AceMissileRack _aimedRack;
	TimeSince _lastStatusLog = 1f;

	// Local two-step link selection (R on first entity, R on second). Cleared after linking.
	GameObject _linkSource;
	string _linkSourceLabel = "";
	HighlightOutline _linkSourceOutline;
	HighlightOutline _linkTargetOutline;
	AceEngineComponent _aimedEngine;
	AceGearboxComponent _aimedGearbox;
	AceFuelTankComponent _aimedFuelTank;
	GameObject _aimedWheelRoot;

	/// <summary>Label of the currently selected link source (for the HUD strip); empty when none.</summary>
	public string LinkSelectionLabel => _linkSource != null && _linkSource.IsValid() ? _linkSourceLabel : "";

	public override string Description => "Spawn ACE guns, ammo crates, missile racks, engines, gearboxes and fuel tanks. RMB selects and links a crate to a weapon or an engine to a gearbox/fuel tank and a gearbox to wheel props/gearboxes (hold E while linking to unlink); R clears the selection. Drive wired guns/racks/crates/mobility with Wirebox inputs.";

	public override string PrimaryAction =>
		SpawnKind == 2 ? ( AimedCrate != null ? "Update crate" : "Spawn crate" )
		: SpawnKind == 3 ? "Spawn rack"
		: SpawnKind == 4 ? "Spawn engine"
		: SpawnKind == 5 ? ( AimedGearbox != null ? "Update gearbox" : "Spawn gearbox" )
		: SpawnKind == 6 ? ( AimedFuelTank != null ? "Update fuel tank" : "Spawn fuel tank" )
		: "Spawn gun";

	/// <summary>The crate currently under the crosshair (null when none).</summary>
	public AceAmmoCrate AimedCrate => _aimedCrate != null && _aimedCrate.IsValid() ? _aimedCrate : null;

	/// <summary>The fuel tank currently under the crosshair (null when none).</summary>
	public AceFuelTankComponent AimedFuelTank => _aimedFuelTank != null && _aimedFuelTank.IsValid() ? _aimedFuelTank : null;

	/// <summary>The gearbox currently under the crosshair (null when none).</summary>
	public AceGearboxComponent AimedGearbox => _aimedGearbox != null && _aimedGearbox.IsValid() ? _aimedGearbox : null;

	public override string SecondaryAction => "Select / link (hold E to unlink)";

	public override string ReloadAction => "Clear link selection";

	/// <summary>Current Crate Config loadout as a transportable object (RPC wire payload).</summary>
	public AceAmmoLoadout CurrentLoadout()
	{
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = PropLengthCm;
		loadout.ProjLengthCm = ProjLengthCm;
		loadout.FillerVolume = FillerVolume;
		loadout.DetDelaySeconds = DetDelaySeconds;
		loadout.ConeAngleDeg = ConeAngleDeg;
		loadout.ConeAngle2Deg = ConeAngle2Deg;
		loadout.HEAllocation = HEAllocation;
		loadout.SubCaliberMult = SubCaliberMult;
		loadout.TracerEnabled = TracerEnabled;
		loadout.FuseTimerSeconds = CrateFuseTimerSeconds;
		loadout.FuseDistanceInches = CrateFuseDistanceInches;
		loadout.FusePrimerSeconds = CrateFusePrimerSeconds;
		loadout.FuseAltitudeInches = CrateFuseAltitudeInches;
		loadout.FusePlungeDepthInches = CrateFusePlungeDepthInches;
		loadout.FusePlungeDelaySeconds = CrateFusePlungeDelaySeconds;
		return loadout;
	}

	/// <summary>Applies a loadout to the tool properties (UI/test helper).</summary>
	public void ApplyLoadout( AceAmmoLoadout loadout )
	{
		if ( loadout == null ) return;
		PropLengthCm = loadout.PropLengthCm;
		ProjLengthCm = loadout.ProjLengthCm;
		FillerVolume = loadout.FillerVolume;
		DetDelaySeconds = loadout.DetDelaySeconds;
		ConeAngleDeg = loadout.ConeAngleDeg;
		ConeAngle2Deg = loadout.ConeAngle2Deg;
		HEAllocation = loadout.HEAllocation;
		SubCaliberMult = loadout.SubCaliberMult;
		TracerEnabled = loadout.TracerEnabled;
		CrateFuseTimerSeconds = loadout.FuseTimerSeconds;
		CrateFuseDistanceInches = loadout.FuseDistanceInches;
		CrateFusePrimerSeconds = loadout.FusePrimerSeconds;
		CrateFuseAltitudeInches = loadout.FuseAltitudeInches;
		CrateFusePlungeDepthInches = loadout.FusePlungeDepthInches;
		CrateFusePlungeDelaySeconds = loadout.FusePlungeDelaySeconds;
	}

	protected override string ToolgunScreenText
	{
		get
		{
			if ( SpawnKind == 2 ) return "CRATE";
			if ( SpawnKind == 3 ) return "RACK";
			if ( SpawnKind == 4 ) return "ENGINE";
			if ( SpawnKind == 5 ) return "GEARBOX";
			if ( SpawnKind == 6 ) return "FUEL";
			return GunId ?? "100mmC";
		}
	}

	/// <summary>
	/// Custom ACE armory sheet: a collapsible tree (Guns / Missiles / Ammo) on top and the
	/// selected item's config below, filling the stock tool sheet. Both panes scroll on
	/// their own; the sheet talks to this tool's public properties and leaves the stock
	/// S&box palette in place. Enforcement stays host-side in AceSpawner.
	/// </summary>
	public void BuildSettingsSheet( Panel body )
	{
		body.Style.PaddingLeft = 0f;
		body.Style.PaddingRight = 0f;
		body.Style.PaddingTop = 0f;
		body.Style.PaddingBottom = 0f;
		body.Style.FlexGrow = 1f;
		body.Style.MinHeight = 0f;
		var sheet = body.AddChild<AceArmorySheet>();
		sheet.Bind( this );
	}

	protected override void OnStart()
	{
		base.OnStart();
		RegisterAction( ToolInput.Primary, () => PrimaryAction, SpawnAtAim );
		RegisterAction( ToolInput.Secondary, () => SecondaryAction, LinkAtAim );
		RegisterAction( ToolInput.Reload, () => ReloadAction, ClearSelectionFromKey );
	}

	public override void OnControl()
	{
		base.OnControl();

		_aim = TraceSelect();
		_aimedGun = null;
		_aimedCrate = null;
		_aimedRack = null;
		_aimedEngine = null;
		_aimedGearbox = null;
		_aimedFuelTank = null;
		_aimedWheelRoot = null;
		if ( _aim.IsValid() && _aim.GameObject != null && _aim.GameObject.IsValid() )
		{
			_aimedGun = _aim.GameObject.GetComponentInParent<AceGun>( true );
			if ( _aimedGun != null && !_aimedGun.IsValid() ) _aimedGun = null;
			if ( _aimedGun == null )
			{
				_aimedRack = _aim.GameObject.GetComponentInParent<AceMissileRack>( true );
				if ( _aimedRack != null && !_aimedRack.IsValid() ) _aimedRack = null;
			}
			if ( _aimedGun == null && _aimedRack == null )
			{
				_aimedCrate = _aim.GameObject.GetComponentInParent<AceAmmoCrate>( true );
				if ( _aimedCrate != null && !_aimedCrate.IsValid() ) _aimedCrate = null;
			}
			if ( _aimedGun == null && _aimedRack == null && _aimedCrate == null )
			{
				// Mobility parts (engine, gearbox, fueltank) and plain wheel props for
				// the gearbox -> prop link path. Only reached when no weapon/crate is aimed.
				_aimedEngine = _aim.GameObject.GetComponentInParent<AceEngineComponent>( true );
				if ( _aimedEngine != null && !_aimedEngine.IsValid() ) _aimedEngine = null;
				if ( _aimedEngine != null ) _aimedWheelRoot = _aimedEngine.GameObject;
				if ( _aimedEngine == null )
				{
					_aimedGearbox = _aim.GameObject.GetComponentInParent<AceGearboxComponent>( true );
					if ( _aimedGearbox != null && !_aimedGearbox.IsValid() ) _aimedGearbox = null;
					if ( _aimedGearbox != null ) _aimedWheelRoot = _aimedGearbox.GameObject;
				}
				if ( _aimedEngine == null && _aimedGearbox == null )
				{
					_aimedFuelTank = _aim.GameObject.GetComponentInParent<AceFuelTankComponent>( true );
					if ( _aimedFuelTank != null && !_aimedFuelTank.IsValid() ) _aimedFuelTank = null;
					if ( _aimedFuelTank != null ) _aimedWheelRoot = _aimedFuelTank.GameObject;
				}
				if ( _aimedEngine == null && _aimedGearbox == null && _aimedFuelTank == null )
				{
					Rigidbody aimedBody = _aim.GameObject.GetComponentInParent<Rigidbody>( true );
					if ( aimedBody != null && aimedBody.IsValid() ) _aimedWheelRoot = aimedBody.GameObject;
				}
			}
		}

		IsValidState = _aim.IsValid();
		if ( IsProxy ) HideLinkHighlights();
		else UpdateLinkHighlights();

		if ( !IsProxy && _aimedGun != null && _lastStatusLog > 2f )
		{
			_lastStatusLog = 0f;
			var bd = AcePoints.ComputeForPart( _aimedGun.GameObject );
			AceLog.Info( $"AceCombatTool: aimed gun '{_aimedGun.GunId}' round={_aimedGun.RoundType} ammo={_aimedGun.AmmoCount} | " + AcePoints.Describe( bd ) );
		}
		else if ( !IsProxy && _aimedGun == null && _aim.IsValid() && _aim.GameObject != null && _aim.GameObject.IsValid()
			&& _aim.GameObject.GetComponentInParent<AceArmor>( true ) != null && _lastStatusLog > 2f )
		{
			// Armor is a target here; armor properties belong to ACE Armor Properties.
			_lastStatusLog = 0f;
			AceLog.Info( "AceCombatTool: aimed at ACE armor (a target). Armor properties are on the ACE Armor Properties tool; set Spawn kind to 1 to place a gun." );
		}
	}

	void SpawnAtAim()
	{
		if ( IsProxy || !_aim.IsValid() ) return;

		ClearLinkSelection();
		AceAmmoLoadout loadout = CurrentLoadout();
		if ( SpawnKind == 2 && AimedCrate != null )
		{
			UpdateCrate( AimedCrate.GameObject, CrateWeaponId, RoundType, loadout.Serialize(), CrateGuidance, CrateFuse );
			ShootEffects( _aim );
			return;
		}
		if ( SpawnKind == 5 && AimedGearbox != null )
		{
			UpdateGearbox( AimedGearbox.GameObject, GearboxId, GearboxTuneCsv );
			ShootEffects( _aim );
			return;
		}
		if ( SpawnKind == 6 && AimedFuelTank != null )
		{
			UpdateFuelTank( AimedFuelTank.GameObject, FuelTankLengthIn, FuelTankWidthIn, FuelTankHeightIn, FuelTankFuelType );
			ShootEffects( _aim );
			return;
		}
		var tx = Placement( _aim, SpawnKind );
		Spawn( tx, SpawnKind, GunId, MissileId, RackId, CrateWeaponId, RoundType, loadout.Serialize(), CrateLengthIn, CrateWidthIn, CrateHeightIn, CrateGuidance, CrateFuse, EngineId, GearboxId, GearboxTuneCsv, FuelTankLengthIn, FuelTankWidthIn, FuelTankHeightIn, FuelTankFuelType );
		ShootEffects( _aim );
	}

	void ClearSelectionFromKey()
	{
		if ( IsProxy ) return;
		if ( _linkSource == null || !_linkSource.IsValid() )
		{
			AceLog.Info( "AceCombatTool: no link selection to clear." );
			return;
		}
		ClearLinkSelection();
		LinkFeedback();
		AceLog.Info( "AceCombatTool: link selection cleared." );
	}

	void ClearLinkSelection()
	{
		_linkSource = null;
		_linkSourceLabel = "";
		HideLinkHighlights();
	}

	GameObject AimedRoot()
	{
		if ( _aimedGun != null && _aimedGun.IsValid() ) return _aimedGun.GameObject;
		if ( _aimedRack != null && _aimedRack.IsValid() ) return _aimedRack.GameObject;
		if ( _aimedCrate != null && _aimedCrate.IsValid() ) return _aimedCrate.GameObject;
		if ( _aimedEngine != null && _aimedEngine.IsValid() ) return _aimedEngine.GameObject;
		if ( _aimedGearbox != null && _aimedGearbox.IsValid() ) return _aimedGearbox.GameObject;
		if ( _aimedFuelTank != null && _aimedFuelTank.IsValid() ) return _aimedFuelTank.GameObject;
		if ( _aimedWheelRoot != null && _aimedWheelRoot.IsValid() ) return _aimedWheelRoot;
		return null;
	}

	/// <summary>Toolgun beam/sound on link clicks (same feedback as a successful spawn/use).</summary>
	void LinkFeedback()
	{
		if ( _aim.IsValid() ) ShootEffects( _aim );
	}

	void EnsureLinkOutlines()
	{
		if ( _linkSourceOutline == null || !_linkSourceOutline.IsValid() )
			_linkSourceOutline = ObjectHighlight.Create( GameObject );
		if ( _linkTargetOutline == null || !_linkTargetOutline.IsValid() )
			_linkTargetOutline = ObjectHighlight.Create( GameObject );
	}

	void HideLinkHighlights()
	{
		HideLinkOutline( _linkSourceOutline );
		HideLinkOutline( _linkTargetOutline );
	}

	// The stock ObjectHighlight.Show/Hide helpers are extension methods; the Breen script
	// VM cannot bind extension methods, so drive the HighlightOutline properties directly.
	void ShowLinkOutline( HighlightOutline outline, GameObject target, HighlightStyle style )
	{
		if ( outline == null || !outline.IsValid() || target == null || !target.IsValid() ) return;
		List<Renderer> targets = outline.Targets;
		if ( targets == null ) return;
		targets.Clear();
		foreach ( Renderer renderer in target.GetComponentsInChildren<Renderer>( true ) )
		{
			if ( renderer != null && renderer.IsValid() ) targets.Add( renderer );
		}
		outline.Color = style.Color;
		outline.ObscuredColor = style.ObscuredColor;
		outline.Width = style.Width;
		outline.Enabled = targets.Count > 0;
	}

	void HideLinkOutline( HighlightOutline outline )
	{
		if ( outline == null || !outline.IsValid() ) return;
		if ( outline.Targets != null ) outline.Targets.Clear();
		outline.Enabled = false;
	}

	/// <summary>
	/// Persistent outline feedback for the two-step link: the selected source stays
	/// outlined, and the entity under the crosshair gets the hover outline until the
	/// link completes or the selection is cleared.
	/// </summary>
	void UpdateLinkHighlights()
	{
		if ( _linkSource == null || !_linkSource.IsValid() )
		{
			HideLinkHighlights();
			return;
		}

		EnsureLinkOutlines();
		if ( _linkSourceOutline != null && _linkSourceOutline.IsValid() )
			ShowLinkOutline( _linkSourceOutline, _linkSource, HighlightStyle.Selected );

		GameObject target = AimedRoot();
		if ( _linkTargetOutline == null || !_linkTargetOutline.IsValid() )
			return;
		if ( target != null && target.IsValid() && target != _linkSource )
			ShowLinkOutline( _linkTargetOutline, target, HighlightStyle.Hovered );
		else
			HideLinkOutline( _linkTargetOutline );
	}

	protected override void OnDisabled()
	{
		base.OnDisabled();
		if ( _linkSourceOutline != null && _linkSourceOutline.IsValid() ) _linkSourceOutline.Destroy();
		if ( _linkTargetOutline != null && _linkTargetOutline.IsValid() ) _linkTargetOutline.Destroy();
		_linkSourceOutline = null;
		_linkTargetOutline = null;
	}

	/// <summary>
	/// Link action (right-click, mirroring upstream ACE Menu): first click selects the
	/// aimed gun/rack/crate; the next click (on a different aimed entity) links them, or
	/// unlinks while Use is held. R (Reload input) clears the pending selection.
	/// </summary>
	void LinkAtAim()
	{
		if ( IsProxy ) return;

		GameObject aimedRoot = null;
		string label = "";
		if ( _aimedGun != null && _aimedGun.IsValid() )
		{
			aimedRoot = _aimedGun.GameObject;
			label = "gun " + ( string.IsNullOrEmpty( _aimedGun.GunId ) ? "?" : _aimedGun.GunId );
		}
		else if ( _aimedRack != null && _aimedRack.IsValid() )
		{
			aimedRoot = _aimedRack.GameObject;
			label = "rack " + ( string.IsNullOrEmpty( _aimedRack.MissileId ) ? "?" : _aimedRack.MissileId );
		}
		else if ( _aimedCrate != null && _aimedCrate.IsValid() )
		{
			aimedRoot = _aimedCrate.GameObject;
			string what = string.IsNullOrEmpty( _aimedCrate.GunId ) ? "unconfigured" : _aimedCrate.GunId;
			string round = string.IsNullOrEmpty( _aimedCrate.RoundType ) ? "?" : _aimedCrate.RoundType;
			label = "crate " + what + "/" + round;
		}
		else if ( _aimedEngine != null && _aimedEngine.IsValid() )
		{
			aimedRoot = _aimedEngine.GameObject;
			label = "engine " + ( string.IsNullOrEmpty( _aimedEngine.EngineId ) ? "?" : _aimedEngine.EngineId );
		}
		else if ( _aimedGearbox != null && _aimedGearbox.IsValid() )
		{
			aimedRoot = _aimedGearbox.GameObject;
			label = "gearbox " + ( string.IsNullOrEmpty( _aimedGearbox.GearboxId ) ? "?" : _aimedGearbox.GearboxId );
		}
		else if ( _aimedFuelTank != null && _aimedFuelTank.IsValid() )
		{
			aimedRoot = _aimedFuelTank.GameObject;
			label = "fuel tank " + ( string.IsNullOrEmpty( _aimedFuelTank.FuelType ) ? "?" : _aimedFuelTank.DisplayName );
		}
		else if ( _aimedWheelRoot != null && _aimedWheelRoot.IsValid() )
		{
			aimedRoot = _aimedWheelRoot;
			label = "prop " + ( string.IsNullOrEmpty( _aimedWheelRoot.Name ) ? "?" : _aimedWheelRoot.Name );
		}

		if ( aimedRoot == null )
		{
			if ( _linkSource != null )
			{
				ClearLinkSelection();
				LinkFeedback();
				AceLog.Info( "AceCombatTool: link selection cleared." );
				AceNotify.Info( Connection.Local, "link_off", "Link selection cleared." );
			}
			else
			{
				AceLog.Info( "AceCombatTool: link mode — aim at an ACE gun/rack/crate/engine/gearbox/tank or a wheel prop and RMB to select it (R clears)." );
				AceNotify.Info( Connection.Local, "link", "Aim at an ACE part (or a wheel prop) and RMB to select it." );
			}
			return;
		}

		if ( _linkSource == null || !_linkSource.IsValid() )
		{
			_linkSource = aimedRoot;
			_linkSourceLabel = label;
			UpdateLinkHighlights();
			LinkFeedback();
			AceLog.Info( $"AceCombatTool: link selected {label}. Aim at the target and RMB to {( Input.Down( "use" ) ? "unlink" : "link" )} (hold E to unlink)." );
			AceNotify.Info( Connection.Local, "link", $"Selected {label}. RMB a target to {( Input.Down( "use" ) ? "unlink" : "link" )} (hold E to unlink, R to clear)." );
			return;
		}

		if ( _linkSource == aimedRoot )
		{
			ClearLinkSelection();
			LinkFeedback();
			AceLog.Info( "AceCombatTool: link selection cleared." );
			AceNotify.Info( Connection.Local, "link_off", "Link selection cleared." );
			return;
		}

		bool unlink = Input.Down( "use" );
		RequestLink( _linkSource, aimedRoot, unlink );
		LinkFeedback();
		ClearLinkSelection();
	}

	/// <summary>
	/// Live props push the player when they spawn overlapping them (e.g. aiming at a
	/// nearby crate/floor). Shift the spawn centre horizontally away from the caller
	/// until the whole collider clears the player capsule + a safety margin.
	/// </summary>
	void SeparateFromPlayer( GameObject root, Player player )
	{
		if ( root == null || !root.IsValid() || player == null || !player.IsValid() ) return;
		BoxCollider collider = root.GetComponent<BoxCollider>();
		Vector3 scale = root.WorldScale;
		if ( scale.x <= 0.0001f || scale.y <= 0.0001f || scale.z <= 0.0001f ) scale = new Vector3( 1f, 1f, 1f );
		float sizeX = collider != null ? MathF.Abs( collider.Scale.x * scale.x ) : 40f;
		float sizeY = collider != null ? MathF.Abs( collider.Scale.y * scale.y ) : 40f;
		float horizontalHalf = 0.5f * MathF.Sqrt( sizeX * sizeX + sizeY * sizeY );
		float clearance = MathF.Max( 64f, horizontalHalf + 58f );

		Vector3 playerPos = player.WorldPosition;
		Vector3 pos = root.WorldPosition;
		Vector3 delta = pos - playerPos;
		delta.z = 0f;
		float dist = delta.Length;
		if ( dist >= clearance ) return;

		Vector3 dir = dist > 0.5f ? delta / dist : new Vector3( player.EyeTransform.Forward.x, player.EyeTransform.Forward.y, 0f );
		if ( dir.LengthSquared < 0.0001f ) dir = Vector3.Forward;
		dir = dir.Normal;
		Vector3 moved = playerPos + dir * clearance;
		moved.z = pos.z;
		root.WorldPosition = moved;
		AceLog.Info( $"AceCombatTool: spawn shifted to {clearance:0}in from player so the live prop does not push them." );
	}

	Transform Placement( SelectionPoint hit, int kind )
	{
		var tx = hit.WorldTransform();
		var normal = tx.Rotation.Forward;
		float yaw = MathF.Atan2( normal.y, normal.x ) * 57.29578f;
		var rotation = Rotation.FromYaw( yaw );
		// The visual builder aligns the prop's collider bottom to this surface z
		// (AceVisuals.PlaceOnSurface), so no fixed lift is needed.
		var position = hit.WorldPosition() + normal * 3f;
		position.z = hit.WorldPosition().z;
		return new Transform( position, rotation );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void Spawn( Transform tx, int kind, string gunId, string missileId, string rackId, string crateWeaponId, string roundType, string loadoutText, float crateLength, float crateWidth, float crateHeight, string guidance, string fuse, string engineId, string gearboxId, string gearboxTune, float tankLength, float tankWidth, float tankHeight, string tankFuelType )
	{
		if ( !FireToolAction( ToolInput.Primary ) ) return;

		AceAmmoLoadout loadout = AceAmmoLoadout.Parse( loadoutText );
		Player callerPlayer = Rpc.Caller != null ? Player.FindForConnection( Rpc.Caller ) : null;
		if ( callerPlayer == null ) callerPlayer = Player.FindLocalPlayer();
		GameObject root = null;
		AceSpawnResult result = null;
		string visualSummary = "";
		string undoLabel = "";

		if ( kind == 1 )
		{
			var data = AceGunDatabase.Get( gunId );
			if ( data == null )
			{
				AceLog.Warning( $"AceCombatTool: unknown gun '{gunId}'" );
				return;
			}
			undoLabel = "ACE Gun " + data.Id;
			// A gun spawn must not inherit out-of-range Crate Config lengths (e.g. 100 mm
			// 30/60 cm sliders on a 7.62 mm MG with a 13 cm case). Clamp to the gun's max
			// round length so ROF/muzzle velocity/heat are computed from a valid round.
			loadout.ClampLengths( AceInfo.MaxTotalLengthForWeapon( data.Id ) );

			bool longBarrel = AceVisuals.ShouldUseLongBarrel( data.Id );
			root = AceSpawner.NewRoot( "ACE Gun " + data.Id, tx.Position, tx.Rotation );
			AceVisualBuild visual = AceVisuals.BuildGunVisual( root, data, longBarrel );
			visualSummary = AceVisuals.DescribeBuild( visual );
			if ( !visual.Loaded )
				AceLog.Warning( $"AceCombatTool: gun '{data.Id}' model missing ({visual.Error}); using placeholder cube" );
			AceVisuals.PlaceOnSurface( root, tx.Position, visual );
			SeparateFromPlayer( root, callerPlayer );
			var body = root.AddComponent<Rigidbody>();
			if ( body != null )
			{
				// Tool props are live physics props: gravity on, motion on, ACE weight.
				body.MotionEnabled = true;
				body.Gravity = true;
				body.MassOverride = (float)data.WeightKg;
			}
			// Guns spawn empty: ammo type/rounds come from a linked ammo crate
			// (upstream ACE first-load behaviour). Magazine size is ACE's magsize
			// (autoloaders/HMGs/GLs/SA); direct-feed guns use 1 ready round.
			string spawnRound = AceInfo.DefaultRound( data );
			int magSize = AceInfo.MagazineSize( data );
			result = AceSpawner.SpawnGunPropWithWire( root, data.Id, spawnRound, loadout, magSize, Rpc.Caller );
			if ( result != null && result.Success )
			{
				AceGun gun = root.GetComponent<AceGun>();
				if ( gun != null )
				{
					gun.MaxAmmo = magSize;
					gun.AmmoCount = 0;
					gun.ApplyLoadout( loadout );
					ApplyGunFeel( gun, data, longBarrel, true );
					// ACE gun class spread: the dispersion cone applied per shot
					// (acf_gun GetInaccuracy, degrees before GunInaccuracyScale).
					AceGunClassData gunClass = data.GetClass();
					gun.Inaccuracy = gunClass != null ? (float)gunClass.Spread : 0f;
					// physical-shells branch: ACE Menu guns use the experimental shell path.
					gun.PhysicalShells = true;
				}
			}
		}
		else if ( kind == 2 )
		{
			float lx = Math.Clamp( crateLength, 5f, 250f );
			float wy = Math.Clamp( crateWidth, 5f, 250f );
			float hz = Math.Clamp( crateHeight, 5f, 250f );
			if ( !AceInfo.IsWeaponRoundAllowed( crateWeaponId, roundType ) )
			{
				AceLog.Warning( $"AceCombatTool: round '{roundType}' not allowed for crate weapon '{crateWeaponId}'" );
				return;
			}
			undoLabel = "Ammo box " + ( crateWeaponId ?? "?" ) + " " + ( roundType ?? "AP" );
			loadout.ClampLengths( AceInfo.MaxTotalLengthForWeapon( crateWeaponId ) );
			root = AceSpawner.NewRoot( "ACE Ammo Crate " + ( crateWeaponId ?? "?" ) + " " + ( roundType ?? "AP" ), tx.Position, tx.Rotation );
			AceVisualBuild crateVisual = AceVisuals.BuildScalableCrateVisual( root, lx, wy, hz );
			visualSummary = AceVisuals.DescribeBuild( crateVisual );
			AceVisuals.PlaceOnSurface( root, tx.Position, crateVisual );
			SeparateFromPlayer( root, callerPlayer );
			var crateBody = root.AddComponent<Rigidbody>();
			if ( crateBody != null )
			{
				crateBody.MotionEnabled = true;
				crateBody.Gravity = true;
				crateBody.MassOverride = MathF.Max( lx * wy * hz / 200f, 1f );
			}
			result = AceSpawner.SpawnAmmoCrateScalableWithWire( root, lx, wy, hz, crateWeaponId, roundType, loadout, guidance, fuse, Rpc.Caller );
		}
		else if ( kind == 3 )
		{
			var spec = AceMissileDatabase.Find( missileId );
			if ( spec == null )
			{
				AceLog.Warning( $"AceCombatTool: unknown missile '{missileId}'" );
				return;
			}
			undoLabel = "Missile Rack " + spec.Id;
			string wantedRack = string.IsNullOrEmpty( rackId ) ? spec.DefaultRack : rackId;
			if ( !AceSpawner.MissileRackAllowed( spec, wantedRack ) )
			{
				AceLog.Warning( $"AceCombatTool: rack '{wantedRack}' does not accept missile '{spec.Id}'; using its preferred rack '{spec.DefaultRack}'" );
				wantedRack = spec.DefaultRack;
			}
			AceRackDef rackDef = AceRackDatabase.Find( wantedRack );
			root = AceSpawner.NewRoot( "ACE Missile Rack " + spec.Id, tx.Position, tx.Rotation );
			AceVisualBuild rackVisual = AceVisuals.BuildRackVisual( root, rackDef, spec );
			visualSummary = AceVisuals.DescribeBuild( rackVisual );
			if ( !rackVisual.Loaded )
				AceLog.Warning( $"AceCombatTool: rack '{wantedRack}' / missile '{spec.Id}' model missing ({rackVisual.Error}); using placeholder cube" );
			AceVisuals.PlaceOnSurface( root, tx.Position, rackVisual );
			SeparateFromPlayer( root, callerPlayer );
			var rackBody = root.AddComponent<Rigidbody>();
			if ( rackBody != null )
			{
				rackBody.MotionEnabled = true;
				rackBody.Gravity = true;
				rackBody.MassOverride = MathF.Max( rackDef != null ? (float)rackDef.WeightKg : (float)spec.WeightKg, 1f );
			}
			// Spawn the rack empty; missiles come from a linked ammo crate.
			result = AceSpawner.SpawnMissileRackPropWithWire( root, spec.Id, 0, Rpc.Caller, wantedRack );
			undoLabel = "Missile Rack " + spec.Id + " (" + wantedRack + ")";
		}
		else if ( kind == 4 )
		{
			AceEngineSpec spec = AceEngineDatabase.Find( engineId );
			if ( spec == null )
			{
				AceLog.Warning( $"AceCombatTool: unknown engine '{engineId}'" );
				return;
			}
			undoLabel = "ACE Engine " + spec.Id;
			root = AceSpawner.NewRoot( "ACE Engine " + spec.Name, tx.Position, tx.Rotation );
			AceVisualBuild engineVisual = AceMobilityVisual.Build( root, spec.Model, new Vector3( 50f, 32f, 32f ) );
			visualSummary = AceMobilityVisual.Describe( "engine", engineVisual );
			if ( !engineVisual.Loaded )
				AceLog.Warning( $"AceCombatTool: engine '{spec.Id}' model missing ({engineVisual.Error}); using placeholder cube" );
			AceVisuals.PlaceOnSurface( root, tx.Position, engineVisual );
			SeparateFromPlayer( root, callerPlayer );
			var engineBody = root.AddComponent<Rigidbody>();
			if ( engineBody != null )
			{
				engineBody.MotionEnabled = true;
				engineBody.Gravity = true;
				engineBody.MassOverride = (float)Math.Max( spec.WeightKg, 1.0 );
			}
			result = AceSpawner.SpawnEnginePropWithWire( root, spec.Id, Rpc.Caller );
		}
		else if ( kind == 5 )
		{
			AceGearboxSpec spec = AceGearboxDatabase.Find( gearboxId );
			if ( spec == null )
			{
				AceLog.Warning( $"AceCombatTool: unknown gearbox '{gearboxId}'" );
				return;
			}
			undoLabel = "ACE Gearbox " + spec.Id;
			root = AceSpawner.NewRoot( "ACE Gearbox " + spec.Name, tx.Position, tx.Rotation );
			AceVisualBuild gearboxVisual = AceMobilityVisual.Build( root, spec.Model, new Vector3( 30f, 20f, 20f ) );
			visualSummary = AceMobilityVisual.Describe( "gearbox", gearboxVisual );
			if ( !gearboxVisual.Loaded )
				AceLog.Warning( $"AceCombatTool: gearbox '{spec.Id}' model missing ({gearboxVisual.Error}); using placeholder cube" );
			AceVisuals.PlaceOnSurface( root, tx.Position, gearboxVisual );
			SeparateFromPlayer( root, callerPlayer );
			var gearboxBody = root.AddComponent<Rigidbody>();
			if ( gearboxBody != null )
			{
				gearboxBody.MotionEnabled = true;
				gearboxBody.Gravity = true;
				gearboxBody.MassOverride = (float)Math.Max( spec.WeightKg, 1.0 );
			}
			result = AceSpawner.SpawnGearboxPropWithWire( root, spec.Id, Rpc.Caller, gearboxTune );
		}
		else if ( kind == 6 )
		{
			string fuelType = string.IsNullOrEmpty( tankFuelType ) ? "Petrol" : tankFuelType;
			if ( !AceFuelTankComponent.IsValidFuelType( fuelType ) )
			{
				AceLog.Warning( $"AceCombatTool: unknown fuel type '{fuelType}'" );
				return;
			}
			float tl = AceFuelTankComponent.ClampDimension( tankLength );
			float tw = AceFuelTankComponent.ClampDimension( tankWidth );
			float th = AceFuelTankComponent.ClampDimension( tankHeight );
			string tankLabel = fuelType + " " + AceFuelMath.DimensionLabel( tl, tw, th );
			undoLabel = "ACE Fuel Tank " + tankLabel;
			root = AceSpawner.NewRoot( "ACE " + tankLabel + ( fuelType == "Electric" ? " Li-Ion Battery" : " Fuel Tank" ), tx.Position, tx.Rotation );
			AceVisualBuild tankVisual = AceVisuals.BuildScalableFuelTankVisual( root, tl, tw, th );
			visualSummary = AceVisuals.DescribeBuild( tankVisual );
			if ( !tankVisual.Loaded )
				AceLog.Warning( $"AceCombatTool: fuel tank model missing ({tankVisual.Error}); using placeholder cube" );
			AceVisuals.PlaceOnSurface( root, tx.Position, tankVisual );
			SeparateFromPlayer( root, callerPlayer );
			var tankBody = root.AddComponent<Rigidbody>();
			if ( tankBody != null )
			{
				tankBody.MotionEnabled = true;
				tankBody.Gravity = true;
				tankBody.MassOverride = (float)Math.Max( AceFuelMath.BoxEmptyMassKg( tl, tw, th ), 1.0 );
			}
			result = AceSpawner.SpawnFuelTankPropWithWire( root, tl, tw, th, fuelType, Rpc.Caller );
		}
		else
		{
			AceLog.Warning( $"AceCombatTool: unknown spawn kind {kind}" );
			return;
		}

		if ( result == null || !result.Success )
		{
			AceLog.Warning( "AceCombatTool: spawn failed: " + ( result == null ? "no result" : result.FailureReason ) );
			if ( root != null && root.IsValid() ) root.Destroy();
			return;
		}

		Track( root );
		AddUndoObject( root, string.IsNullOrEmpty( undoLabel ) ? Name : undoLabel );
		AceLog.Info( $"AceCombatTool: spawned '{root.Name}' category={result.Category} id={result.SpawnId} owner={( Rpc.Caller == null ? "null" : "caller" )} visual=[{visualSummary}]" );
		FirePostToolAction( ToolInput.Primary );
	}

	/// <summary>
	/// ACE Menu LMB on an existing gearbox (upstream acf_gearbox:Update): updates the
	/// gearbox id (same model only) and/or ratio/Final Drive/reverse/CVT tune in place.
	/// Links, health and wire companions survive; host-authoritative with the same
	/// edit/range checks as the fuel tank update.
	/// </summary>
	[Rpc.Host( NetFlags.OwnerOnly )]
	void UpdateGearbox( GameObject gearboxGo, string gearboxId, string gearboxTune )
	{
		if ( !FireToolAction( ToolInput.Primary ) ) return;
		if ( gearboxGo == null || !gearboxGo.IsValid() )
		{
			AceLog.Warning( "AceCombatTool: gearbox update needs a valid gearbox object" );
			return;
		}
		AceGearboxComponent gearbox = gearboxGo.GetComponentInParent<AceGearboxComponent>( true );
		if ( gearbox == null || !gearbox.IsValid() )
		{
			AceLog.Warning( "AceCombatTool: aimed object is not an ACE gearbox" );
			return;
		}
		if ( Rpc.Caller != null && !AceToolkit.CanEdit( gearbox.GameObject, Rpc.Caller ) )
		{
			AceLog.Warning( "AceCombatTool: gearbox update denied (no access)" );
			AceNotify.Fail( Rpc.Caller, "lock", "Cannot update gearbox: no access." );
			return;
		}
		if ( !AceToolkit.CallerCanReach( gearbox.GameObject, null, Rpc.Caller ) )
		{
			AceLog.Warning( "AceCombatTool: gearbox update denied (too far)" );
			AceNotify.Fail( Rpc.Caller, "lock", "Cannot update gearbox: too far away." );
			return;
		}
		string message;
		bool updated = gearbox.ApplyGearboxUpdate( gearboxId, gearboxTune, out message );
		if ( !updated )
		{
			AceLog.Warning( "AceCombatTool: gearbox update failed: " + message );
			AceNotify.Fail( Rpc.Caller, "error", "Gearbox update failed: " + message );
			return;
		}
		AceLog.Info( $"AceCombatTool: {message} [{gearbox.GearboxId}] tune='{gearbox.GearTuneCsv}'" );
		AceNotify.Success( Rpc.Caller, "settings", message );
		FirePostToolAction( ToolInput.Primary );
	}

	/// <summary>
	/// In-place crate reconfiguration (upstream acemenu LeftClick on an acf_ammo with
	/// CanUpdate). Host-only; mirrors the Spawn RPC pattern and keeps the existing
	/// crate entity, model and dimensions.
	/// </summary>
	[Rpc.Host( NetFlags.OwnerOnly )]
	void UpdateCrate( GameObject crateGo, string crateWeaponId, string roundType, string loadoutText, string guidance, string fuse )
	{
		if ( !FireToolAction( ToolInput.Primary ) ) return;
		if ( crateGo == null || !crateGo.IsValid() )
		{
			AceLog.Warning( "AceCombatTool: crate update needs a valid crate object" );
			return;
		}
		AceAmmoCrate crate = crateGo.GetComponentInParent<AceAmmoCrate>( true );
		if ( crate == null || !crate.IsValid() )
		{
			AceLog.Warning( "AceCombatTool: aimed object is not an ACE ammo crate" );
			return;
		}
		if ( Rpc.Caller != null && !AceToolkit.CanEdit( crate.GameObject, Rpc.Caller ) )
		{
			AceLog.Warning( "AceCombatTool: crate update denied (no access)" );
			return;
		}

		if ( !AceInfo.IsWeaponRoundAllowed( crateWeaponId, roundType ) )
		{
			AceLog.Warning( $"AceCombatTool: round '{roundType}' not allowed for crate weapon '{crateWeaponId}'" );
			return;
		}
		AceDamageGunDefinition definition = AceInfo.DefinitionForWeapon( crateWeaponId );
		if ( definition == null )
		{
			AceLog.Warning( $"AceCombatTool: unknown gun or missile '{crateWeaponId}' for crate update" );
			return;
		}

		AceAmmoLoadout loadout = AceAmmoLoadout.Parse( loadoutText );
		loadout.ClampLengths( AceInfo.MaxTotalLengthForWeapon( crateWeaponId ) );
		AceDamageRoundData round = AceDamageRoundConverter.Convert( roundType, definition, loadout.ToInput() );
		if ( round == null )
		{
			AceLog.Warning( $"AceCombatTool: round conversion failed for '{roundType}' ({crateWeaponId})" );
			return;
		}

		string message;
		bool updated = crate.UpdateConfiguration( crateWeaponId, roundType, definition, round, loadout, guidance, fuse, out message );
		if ( !updated )
		{
			AceLog.Warning( "AceCombatTool: crate update failed: " + message );
			return;
		}
		AceLog.Info( $"AceCombatTool: {message} [{crateWeaponId}/{roundType}]" );
		FirePostToolAction( ToolInput.Primary );
	}

	/// <summary>
	/// ACE Menu LMB on an existing fuel tank (acf_fueltank:Update): resizes the tank and
	/// changes the fuel type in place, preserving the filled fraction and unlinking
	/// engines when the fuel type changes. Host-only (same RPC pattern as UpdateCrate).
	/// </summary>
	[Rpc.Host( NetFlags.OwnerOnly )]
	void UpdateFuelTank( GameObject tankGo, float lengthIn, float widthIn, float heightIn, string fuelType )
	{
		if ( !FireToolAction( ToolInput.Primary ) ) return;
		if ( tankGo == null || !tankGo.IsValid() )
		{
			AceLog.Warning( "AceCombatTool: fuel tank update needs a valid tank object" );
			return;
		}
		AceFuelTankComponent tank = tankGo.GetComponentInParent<AceFuelTankComponent>( true );
		if ( tank == null || !tank.IsValid() )
		{
			AceLog.Warning( "AceCombatTool: aimed object is not an ACE fuel tank" );
			return;
		}
		if ( Rpc.Caller != null && !AceToolkit.CanEdit( tank.GameObject, Rpc.Caller ) )
		{
			AceLog.Warning( "AceCombatTool: fuel tank update denied (no access)" );
			AceNotify.Fail( Rpc.Caller, "lock", "Cannot update fuel tank: no access." );
			return;
		}
		if ( !AceToolkit.CallerCanReach( tank.GameObject, null, Rpc.Caller ) )
		{
			AceLog.Warning( "AceCombatTool: fuel tank update denied (too far)" );
			AceNotify.Fail( Rpc.Caller, "lock", "Cannot update fuel tank: too far away." );
			return;
		}
		string message;
		bool updated = tank.ApplyUpdate( lengthIn, widthIn, heightIn, fuelType, out message );
		if ( !updated )
		{
			AceLog.Warning( "AceCombatTool: fuel tank update failed: " + message );
			AceNotify.Fail( Rpc.Caller, "error", "Fuel tank update failed: " + message );
			return;
		}
		AceVisuals.RescaleScalableVisual( tank.GameObject, tank.LengthIn, tank.WidthIn, tank.HeightIn );
		AceLog.Info( $"AceCombatTool: {message} [{tank.LengthIn:0.#}x{tank.WidthIn:0.#}x{tank.HeightIn:0.#}in {tank.FuelType}]" );
		AceNotify.Success( Rpc.Caller, "local_gas_station", message );
		FirePostToolAction( ToolInput.Primary );
	}

	/// <summary>
	/// Applies ACE-derived fire/reload/heat parameters after the spawner has built the gun.
	/// Spawner/probe defaults stay untouched (ReloadSeconds 0 = instant, HeatEnabled false);
	/// only ACE Menu-tool spawned guns get the full feel.
	/// </summary>
	public static void ApplyGunFeel( AceGun gun, AceGunData data, bool longBarrel, bool visibleProjectile = false )
	{
		if ( gun == null || !gun.IsValid() || data == null ) return;
		AceGunClassData cls = data.GetClass();
		double rps = 0.0;
		try
		{
			AceDamageGunDefinition def = AceGunAdapters.ToDamageGunDefinition( data );
			AceDamageRoundData roundData = AceDamageRoundConverter.Convert( gun.RoundType, def, gun.BuildInput() );
			if ( roundData != null ) rps = AcePoints.ConfiguredRps( data, cls, roundData );
		}
		catch ( Exception ex )
		{
			AceLog.Warning( $"AceCombatTool: ROF calculation failed for '{data.Id}': {ex.Message}" );
		}
		if ( rps <= 0.0 ) rps = 0.5;
		float rpsF = (float)rps;
		gun.FireIntervalSeconds = 1f / rpsF;
		gun.ReloadSeconds = 1f / rpsF;
		gun.MagReloadSeconds = data.HasMagSize && data.HasMagReload && data.MagSize > 1 ? (float)data.MagReload : 0f;
		gun.HeatEnabled = true;
		gun.MaxHeatC = 200f;
		gun.TemperatureC = 20f;
		gun.LongBarrel = longBarrel;
		gun.VisualFxEnabled = true;
		// Ballistics: every ACE Menu gun (high RPM included) flies physical shells:
		// the shell entity steps ACE gravity + quadratic drag and traces as it moves,
		// so impacts happen where the round actually is. Spawner/probe guns keep the
		// component defaults (PhysicalShells/FlightMode off) so deterministic probe
		// expectations stay straight-line unless a probe opts in.
		// 8 ms steps are 2x finer than ACE's own per-tick (66 Hz) ballistics; high-RPM
		// automatic guns use 16 ms steps (ACE tick parity). Flight budgets below are
		// far-off safety ceilings only (user playtest: they must not cut off deliberate
		// long shots on large S&box maps; ~99% of shells strike terrain/world bounds,
		// and mag/reload limits bound sustained-burst pile-up).
		gun.FlightMode = true;
		gun.FlightGravityInPerSec2 = 600f;
		gun.FlightStepSeconds = 0.008f;
		gun.PhysicalShells = true;
		gun.ProjectileTravel = visibleProjectile;
		bool artillery = rps <= 1.5;
		bool rotary = rps > 40.0;
		bool highRpm = rps > 8.0 && !rotary;
		if ( artillery )
		{
			// Cannons/howitzers/mortars: enough path + flight time for high arcs
			// (a 290mm howitzer at 45-60 degrees flies ~30-40 s, ~5-6 km).
			gun.RangeInches = 300000f;
			gun.FlightMaxSubsteps = 6500; // 52 s at 8 ms
		}
		else if ( rotary )
		{
			// Rotary autocannons (60+ rps): same generous ceiling as other classes;
			// belts/reload breaks bound pile-up in practice.
			gun.FlightStepSeconds = 0.016f;
			gun.RangeInches = 300000f;
			gun.FlightMaxSubsteps = 1250; // 20 s at 16 ms
		}
		else if ( highRpm )
		{
			// Autocannons / HMGs / machineguns: ACE-tick (16 ms) steps, generous
			// range/lifetime ceilings so long deliberate shots are never cut off.
			gun.FlightStepSeconds = 0.016f;
			gun.RangeInches = 300000f;
			gun.FlightMaxSubsteps = 1250; // 20 s at 16 ms
		}
		else
		{
			// Single-shot / low-rate guns: same generous ceilings.
			gun.RangeInches = 300000f;
			gun.FlightMaxSubsteps = 2500; // 20 s at 8 ms
		}
		AceLog.Info( $"AceCombatTool: gun '{data.Id}' feel rps={rps:0.###} interval={gun.FireIntervalSeconds:0.###}s reload={gun.ReloadSeconds:0.##}s"
			+ ( gun.MagReloadSeconds > 0f ? $"+mag={gun.MagReloadSeconds:0.#}s(empty)" : "" )
			+ $" heat=on threshold={gun.MaxHeatC:0.#}C longbarrel={longBarrel}"
			+ $" physical=on gravity={gun.FlightGravityInPerSec2:0}in/s2 step={gun.FlightStepSeconds:0.###}s range={gun.RangeInches:0}in substeps={gun.FlightMaxSubsteps}" );
	}

	/// <summary>Local name for a link pair / toast message (engine, gearbox, tank, gun, rack, crate, prop).</summary>
	string LinkTargetLabel( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return "entity";
		AceEngineComponent engine = go.GetComponentInParent<AceEngineComponent>( true );
		if ( engine != null && engine.IsValid() ) return "engine " + ( string.IsNullOrEmpty( engine.EngineId ) ? engine.GameObject.Name : engine.EngineId );
		AceGearboxComponent gearbox = go.GetComponentInParent<AceGearboxComponent>( true );
		if ( gearbox != null && gearbox.IsValid() ) return "gearbox " + ( string.IsNullOrEmpty( gearbox.GearboxId ) ? gearbox.GameObject.Name : gearbox.GearboxId );
		AceFuelTankComponent tank = go.GetComponentInParent<AceFuelTankComponent>( true );
		if ( tank != null && tank.IsValid() ) return "fuel tank " + tank.DisplayName;
		AceGun gun = go.GetComponentInParent<AceGun>( true );
		if ( gun != null && gun.IsValid() ) return "gun " + ( string.IsNullOrEmpty( gun.GunId ) ? gun.GameObject.Name : gun.GunId );
		AceMissileRack rack = go.GetComponentInParent<AceMissileRack>( true );
		if ( rack != null && rack.IsValid() ) return "rack " + ( string.IsNullOrEmpty( rack.MissileId ) ? rack.GameObject.Name : rack.MissileId );
		AceAmmoCrate crate = go.GetComponentInParent<AceAmmoCrate>( true );
		if ( crate != null && crate.IsValid() ) return "crate " + ( string.IsNullOrEmpty( crate.GunId ) ? "unconfigured" : crate.GunId );
		return "prop " + ( string.IsNullOrEmpty( go.Name ) ? "?" : go.Name );
	}

	/// <summary>
	/// Host-side link/unlink action. Marked [Rpc.Host(OwnerOnly)] so a client's RMB
	/// request reaches the host (the engine/gearbox link rules are host-authoritative);
	/// RPC.Caller is the requesting player so the success/failure toast goes to them
	/// (and the host's own player gets a local toast when Caller is null).
	/// </summary>
	[Rpc.Host( NetFlags.OwnerOnly )]
	void RequestLink( GameObject a, GameObject b, bool unlink )
	{
		if ( a == null || !a.IsValid() || b == null || !b.IsValid() )
		{
			AceLog.Warning( "AceCombatTool: link needs two valid entities" );
			AceNotify.Fail( Rpc.Caller, "link_off", "Link failed: needs two valid entities." );
			return;
		}
		if ( !AceToolkit.CallerCanReach( a, b, Rpc.Caller ) )
		{
			AceLog.Warning( "AceCombatTool: link rejected (caller too far from target)" );
			AceNotify.Fail( Rpc.Caller, "link_off", "Link failed: you are too far from the target." );
			return;
		}
		bool ammoPair = AceMobilityLink.IsAmmoPair( a, b );
		string linkError = "";
		bool ok;
		if ( ammoPair )
			ok = unlink ? AceAmmoLink.Unlink( a, b, Rpc.Caller, out linkError ) : AceAmmoLink.Link( a, b, Rpc.Caller, out linkError );
		else
		{
			AceMobilityLinkResult mobilityResult = unlink
				? AceMobilityLink.Unlink( a, b, Rpc.Caller )
				: AceMobilityLink.Link( a, b, Rpc.Caller );
			ok = mobilityResult != null && mobilityResult.Ok;
			linkError = mobilityResult != null ? mobilityResult.Error : "no result";
		}
		if ( !ok )
		{
			if ( string.IsNullOrEmpty( linkError ) ) linkError = "unknown error";
			AceLog.Warning( "AceCombatTool: " + ( unlink ? "unlink" : "link" ) + " failed: " + linkError );
			AceNotify.Fail( Rpc.Caller, unlink ? "link_off" : "link", ( unlink ? "Unlink failed: " : "Link failed: " ) + linkError );
			return;
		}

		if ( ammoPair )
		{
			AceLog.Info( "AceCombatTool: " + ( unlink ? "unlinked" : "linked" ) + " ammo crate/weapon" );
			AceNotify.Success( Rpc.Caller, unlink ? "link_off" : "link", unlink ? "Ammo unlinked." : $"Ammo linked: {LinkTargetLabel( a )} ↔ {LinkTargetLabel( b )}." );
			if ( !unlink )
			{
				// A linked crate changes the gun's round, so refresh its ACE ROF/reload feel.
				AceGun gun = a.GetComponentInParent<AceGun>( true );
				if ( gun == null ) gun = b.GetComponentInParent<AceGun>( true );
				if ( gun != null && gun.IsValid() )
				{
					AceGunData data = AceGunDatabase.Get( gun.GunId );
					if ( data != null )
					{
						// A linked gun (even one placed before the physical-shell change or
						// via another spawn path) gets the full ACE Menu feel and physical
						// shells; otherwise it would stay on the synchronous old path.
						gun.PhysicalShells = true;
						ApplyGunFeel( gun, data, gun.LongBarrel, true );
					}
				}
			}
		}
		else
		{
			string pair = $"{LinkTargetLabel( a )} ↔ {LinkTargetLabel( b )}";
			AceLog.Info( "AceCombatTool: " + ( unlink ? "unlinked" : "linked" ) + " ACE mobility pair: " + pair );
			AceNotify.Success( Rpc.Caller, unlink ? "link_off" : "link", ( unlink ? "Unlinked: " : "Linked: " ) + pair + "." );
		}
	}
}
