// ACE Menu sheet: the custom ACE spawn/configure tool sheet.
//
// Layout mirrors GMod ACE's menu: the top pane is a collapsible file tree
// (Guns -> classes -> guns; Missiles -> groups -> missiles/racks; Ammo ->
// AP/HE round groups -> rounds; Mobility -> Engines/Gearboxes/Fuel Tanks;
// Options -> Client/Server), and the bottom pane shows the selected item's
// configuration. Both panes scroll independently; selecting an item never
// swaps the whole sheet. Nested rows draw a vertical guide line per ancestor
// level (14px indent, 3px lines) so tree membership stays readable.
//
// ACE semantics enforced here:
//  - Guns spawn without an ammo selection; a linked ammo crate feeds them.
//  - Missiles select a RACK from a dropdown of every rack the missile may ride
//    (preferred rack first, then its whitelist); the chosen rack decides the
//    spawned prop's model, capacity and weight. No warhead or loaded-count choice
//    at spawn; ammo/guidance/fuse live on the ammo crate (Crate Config).
//  - Ammo selects a round for Crate Config: procedural X:Y:Z dimensions,
//    configured gun/missile (filtered by round compatibility), guidance/fuse
//    for missile ammo, and loadout sliders. Capacity follows ACE geometry.
//
// Themed with the stock S&box tool-window palette: follows the interface theme
// toggle (dark default, `.sandbox-light` root class = stock Light palette; see
// ace_ui.scss), so the panes read as native chrome in either theme. Native
// SliderControl is used for crate/loadout sliders, and the top tree scrolls
// with a scaled wheel step. Crate Config picks one of ACE's per-round slider
// sets and auto-adjusts min/max/clamps live (AMR-style coupling).
using System;
using System.Collections.Generic;
using System.Globalization;
using Sandbox.UI;

public sealed class AceArmorySheet : Panel
{
	AceCombatTool _tool;
	Scene _scene;

	// Current selection: gun | missile | crate (crate = Crate Config for the
	// round stored in _tool.RoundType).
	string _kind = "gun";
	string _optionsSide = "server";
	string _gunId = "";
	string _missileId = "";
	string _engineId = "";
	string _gearboxId = "";

	// Tree indentation: 14px leaves a 3px guide-line gutter before each child level.
	const float TreeBasePad = 4f;
	const float TreeIndent = 14f;

	// Expanded tree folders by stable key ("root:guns", "class:C", ...).
	readonly Dictionary<string, bool> _open = new Dictionary<string, bool>();

	AceSlowScrollPanel _treePane;
	Panel _detailPane;
	int _treeRowIndex;
	int _selectedRowIndex = -1;
	bool _revealPending;
	int _revealDelay;
	bool _treeRestorePending;
	int _treeRestoreDelay;
	Vector2 _treeRestoreTarget;
	bool _detailTopPending;
	int _detailTopDelay;
	bool _detailRestorePending;
	int _detailRestoreDelay;
	Vector2 _detailRestoreTarget;
	bool _selectScrollPending;
	int _selectScrollDelay;
	int _selectScrollIndex;
	Panel _selectScrollList;

	// Live Crate Config preview labels.
	Label _crateCapacity;
	Label _crateSpeed;
	Label _cratePenName;
	Label _cratePen;
	Label _cratePen2;
	Panel _cratePen2Row;
	Label _crateCost;
	Panel _crateNoteBox;
	Label _crateNote;
	Label _crateMissileSpeed;
	Panel _crateMissileSpeedRow;
	Label _loadoutSummary;
	Panel _tracerToggle;
	IconPanel _tracerToggleIcon;
	Label _tracerToggleLabel;
	Label _tracerToggleNote;
	readonly List<AceLoadoutSliderRow> _loadoutSliders = new List<AceLoadoutSliderRow>();
	bool _syncingLoadout;

	// Live procedural Fuel Tank Config preview labels.
	Label _tankCapLabel;
	Label _tankEmptyLabel;
	Label _tankFullLabel;
	Label _tankNameLabel;

	// Gearbox ratio tune (ACE Menu sliders; upstream GearTable/FinalDrive sliders).
	AceGearboxTune _gbTune;
	string _gbTuneId = "";
	readonly Dictionary<string, string> _gbTuneCache = new Dictionary<string, string>();
	Label _gbFinalLabel;
	Label _gbRatiosLabel;
	Label _gbReverseLabel;
	Label _gbCvtLabel;
	readonly List<SliderControl> _gbSliders = new List<SliderControl>();
	readonly List<AceInlineNumber> _gbSliderReadouts = new List<AceInlineNumber>();
	readonly List<int> _gbSliderSlots = new List<int>();
	// Every editable numeric readout in the current detail pane; Tick polls the one being edited.
	readonly List<AceInlineNumber> _numberReadouts = new List<AceInlineNumber>();

	// ---------------------------------------------------------------- lifecycle

	public void Bind( AceCombatTool tool )
	{
		_tool = tool;
		_scene = tool != null ? tool.Scene : null;
		StyleSheet.Load( "/ace/ui/ace_ui.scss" );
		AddClass( "ace-sheet" );
		AddClass( "fills-sheet" );
		AddClass( "ace-armory" );
		if ( _tool == null ) return;

		_open.Clear();
		LoadSelectionFromTool();
		OpenSelectionPath();
		BuildShell();
		RebuildTree( true );
		RebuildDetails();
	}

	public override void Tick()
	{
		base.Tick();
		for ( int i = 0; i < _numberReadouts.Count; i++ )
		{
			AceInlineNumber readout = _numberReadouts[i];
			if ( readout != null && readout.IsValid() && readout.Editing ) readout.TickEditing();
		}

		if ( _revealPending )
		{
			if ( _revealDelay-- > 0 ) return;
			_revealPending = false;
			if ( _treePane != null && _treePane.IsValid() && _selectedRowIndex >= 0 )
			{
				float y = MathF.Max( 0f, ( _selectedRowIndex - 2 ) * 25f );
				_treePane.ScrollTo( new Vector2( 0f, y ) );
			}
		}
		else if ( _treeRestorePending )
		{
			if ( _treeRestoreDelay-- > 0 ) return;
			_treeRestorePending = false;
			if ( _treePane != null && _treePane.IsValid() )
				_treePane.ScrollTo( _treeRestoreTarget );
		}

		if ( _detailRestorePending )
		{
			if ( _detailRestoreDelay-- > 0 ) return;
			_detailRestorePending = false;
			if ( _detailPane != null && _detailPane.IsValid() )
				_detailPane.ScrollTo( _detailRestoreTarget );
		}
		else if ( _detailTopPending )
		{
			if ( _detailTopDelay-- > 0 ) return;
			_detailTopPending = false;
			if ( _detailPane != null && _detailPane.IsValid() )
				_detailPane.ScrollTo( Vector2.Zero );
		}

		if ( _selectScrollPending )
		{
			if ( _selectScrollDelay-- > 0 ) return;
			_selectScrollPending = false;
			if ( _selectScrollList != null && _selectScrollList.IsValid() )
			{
				float y = MathF.Max( 0f, ( _selectScrollIndex - 2 ) * 23f );
				_selectScrollList.ScrollTo( new Vector2( 0f, y ) );
			}
		}

	}

	// ------------------------------------------------------------------ helpers

	Label AddLabel( Panel parent, string className, string text )
	{
		Label label = parent.AddChild<Label>( className );
		if ( label != null ) label.Text = text ?? "";
		return label;
	}

	/// <summary>Create an editable numeric readout and register it for Tick polling while editing.</summary>
	AceInlineNumber AddNumberReadout( Panel parent )
	{
		AceInlineNumber readout = parent.AddChild<AceInlineNumber>();
		if ( readout != null ) _numberReadouts.Add( readout );
		return readout;
	}

	Panel AddClickable( Panel parent, string className, Action onClick )
	{
		Panel panel = parent.AddChild<Panel>( className );
		if ( panel != null && onClick != null ) panel.AddEventListener( "onclick", onClick );
		return panel;
	}

	IconPanel AddIcon( Panel parent, string className, string glyph )
	{
		IconPanel icon = parent.AddChild<IconPanel>( string.IsNullOrEmpty( className ) ? "icon" : className );
		if ( icon != null ) icon.Text = glyph ?? "";
		return icon;
	}

	void SetLabelText( Label label, string text )
	{
		if ( label == null || !label.IsValid() ) return;
		label.Text = text ?? "";
	}

	static float SnapSlider( float value, float min, float max, float step )
	{
		if ( step > 0f ) value = MathF.Round( value / step ) * step;
		return Math.Clamp( value, min, max );
	}

	static string FormatSlider( float value, string unit )
	{
		if ( unit == "in" ) return value.ToString( "0.######" ) + " in";
		if ( unit == "s" ) return value.ToString( "0.######" ) + " s";
		if ( unit == "cm³" )
		{
			int cm3 = (int)MathF.Round( value );
			return cm3 + " cm³";
		}
		int n = (int)MathF.Round( value );
		if ( unit == "cm" ) return n + " cm";
		if ( unit == "rds" ) return n + ( n == 1 ? " rd" : " rds" );
		return n + " " + unit;
	}

	/// <summary>Slider readout with an explicit numeric format (gear ratios need decimals; legacy sliders round to ints).</summary>
	static string FormatSliderValue( float value, string unit, string format )
	{
		if ( string.IsNullOrEmpty( format ) ) return FormatSlider( value, unit );
		string num = value.ToString( format );
		return string.IsNullOrEmpty( unit ) ? num : num + " " + unit;
	}

	// ------------------------------------------------------------ tool selection

	AceGunData FirstGun()
	{
		foreach ( AceGunData gun in AceGunDatabase.All() )
		{
			if ( gun != null ) return gun;
		}
		return null;
	}

	AceMissileSpec FirstMissile()
	{
		for ( int i = 0; i < AceMissileDatabase.Missiles.Length; i++ )
		{
			if ( AceMissileDatabase.Missiles[i] != null ) return AceMissileDatabase.Missiles[i];
		}
		return null;
	}

	AceMissileSpec CratesConfiguredMissile()
	{
		if ( _tool == null ) return null;
		if ( AceGunDatabase.Get( _tool.CrateWeaponId ) != null ) return null;
		return AceMissileDatabase.Find( _tool.CrateWeaponId );
	}

	/// <summary>Keeps Crate Config coherent: configured weapon exists, round is allowed, guidance/fuse are valid.</summary>
	void EnsureCrateConfig()
	{
		if ( _tool == null ) return;
		if ( string.IsNullOrEmpty( _tool.RoundType ) ) _tool.RoundType = "AP";

		bool weaponIsGun = AceGunDatabase.Get( _tool.CrateWeaponId ) != null;
		bool weaponIsMissile = AceMissileDatabase.Find( _tool.CrateWeaponId ) != null;
		if ( !weaponIsGun && !weaponIsMissile )
		{
			AceWeaponChoice pick = AceInfo.IsRuntimeRound( _tool.RoundType ) ? AceWeaponCatalog.FirstForRound( _tool.RoundType ) : null;
			if ( pick != null )
			{
				_tool.CrateWeaponId = pick.Id;
			}
			else
			{
				AceGunData fallback = FirstGun();
				if ( fallback != null ) _tool.CrateWeaponId = fallback.Id;
			}
		}

		// Round must be runtime-selectable for the configured weapon.
		if ( !AceInfo.IsWeaponRoundAllowed( _tool.CrateWeaponId, _tool.RoundType ) )
		{
			if ( AceInfo.IsRuntimeRound( _tool.RoundType ) )
			{
				// Round is valid: pick the first compatible weapon (smallest calibre category).
				AceWeaponChoice pick = AceWeaponCatalog.FirstForRound( _tool.RoundType );
				if ( pick != null ) _tool.CrateWeaponId = pick.Id;
			}
			else
			{
				List<string> allowed = AceInfo.AllowedRoundsForWeapon( _tool.CrateWeaponId );
				if ( allowed.Count > 0 ) _tool.RoundType = allowed[0];
				else _tool.RoundType = "AP";
			}
		}

		ClampLoadoutToWeapon();

		// A fresh filler round (HE/APHE/HEAT/HESH/HP) started at filler 0, which makes
		// HE explode for nothing and HEAT fire an empty shaped charge. Prefill the
		// maximum filler the geometry allows when the slider is still empty; the user
		// can drag it down afterwards.
		if ( AceLoadoutRules.IsFillerRound( _tool.RoundType ) && _tool.FillerVolume <= 0.001f )
		{
			double maxFiller = MaxFillerVolumeFor( _tool.CrateWeaponId, _tool.RoundType, _tool.CurrentLoadout() );
			if ( maxFiller > 0.001 ) _tool.FillerVolume = (float)maxFiller;
		}

		AceMissileSpec missile = CratesConfiguredMissile();
		if ( missile != null ) EnsureMissileAmmoConfig( missile );
		EnsureCrateFitsRound();
	}

	/// <summary>
	/// A fresh crate (10x10x10 in) cannot hold most rounds, so ACE's geometry formula
	/// returned capacity 0: the crate spawned empty and a linked launcher could never
	/// load. When the current dimensions cannot fit even one round, grow them to fit
	/// one (the user can still shrink them afterwards; 0 capacity is ACE behaviour).
	/// </summary>
	void EnsureCrateFitsRound()
	{
		if ( _tool == null ) return;
		if ( string.IsNullOrEmpty( _tool.CrateWeaponId ) || string.IsNullOrEmpty( _tool.RoundType ) || _tool.RoundType == "Refill" ) return;
		AceCratePreview preview = AceInfo.PreviewCrateScalable(
			_tool.CrateLengthIn, _tool.CrateWidthIn, _tool.CrateHeightIn,
			_tool.CrateWeaponId, _tool.RoundType, _tool.CurrentLoadout().ToInput() );
		if ( preview == null || !preview.Valid || preview.Capacity > 0 ) return;
		AceDamageGunDefinition def = AceInfo.DefinitionForWeapon( _tool.CrateWeaponId );
		AceDamageRoundData round = AceInfo.ConvertRound( _tool.CrateWeaponId, _tool.RoundType, _tool.CurrentLoadout().ToInput() );
		if ( def == null || round == null ) return;
		float needLength = (float)Math.Ceiling( ( round.PropLength + round.ProjLength ) / AceDamageConstants.AmmoLengthMul / 2.54 + 0.01 );
		float needWidth = (float)Math.Ceiling( def.CaliberCm / AceDamageConstants.AmmoWidthMul / 2.54 + 0.01 );
		AceMissileSpec fitSpec = AceMissileDatabase.Find( _tool.CrateWeaponId );
		if ( fitSpec != null && fitSpec.LengthCm > 0.0 )
		{
			// Missile crates pack by physical missile length/diameter (see AceInfo preview).
			needLength = (float)Math.Ceiling( fitSpec.LengthCm / 2.54 + 0.01 );
			double fitDiam = fitSpec.ModelDiameterCm > 0.0 ? fitSpec.ModelDiameterCm : fitSpec.CaliberCm;
			needWidth = (float)Math.Ceiling( fitDiam / AceDamageConstants.AmmoWidthMul / 2.54 + 0.01 );
		}
		if ( needLength > 250f || needWidth > 250f || needLength <= 0f || needWidth <= 0f ) return;
		_tool.CrateLengthIn = Math.Clamp( Math.Max( _tool.CrateLengthIn, needLength ), 5f, 250f );
		_tool.CrateWidthIn = Math.Clamp( Math.Max( _tool.CrateWidthIn, needWidth ), 5f, 250f );
		_tool.CrateHeightIn = Math.Clamp( Math.Max( _tool.CrateHeightIn, needWidth ), 5f, 250f );
		AceLog.Info( $"AceArmory: crate too small for {_tool.RoundType} ({_tool.CrateWeaponId}); auto-sized to {_tool.CrateLengthIn:0.#}x{_tool.CrateWidthIn:0.#}x{_tool.CrateHeightIn:0.#}in" );
	}

	/// <summary>Keeps propellant+projectile within the configured weapon's max shell length (ACE couples them).</summary>
	void ClampLoadoutToWeapon()
	{
		if ( _tool == null ) return;
		double maxTotal = AceInfo.MaxTotalLengthForWeapon( _tool.CrateWeaponId );
		if ( maxTotal <= 0.0 ) return;

		float limit = Math.Max( (float)maxTotal, 0.2f );
		float minLen = 0.01f;
		float prop = Math.Clamp( _tool.PropLengthCm, minLen, 1000f );
		float proj = Math.Clamp( _tool.ProjLengthCm, minLen, 1000f );
		if ( prop + proj > limit )
		{
			float ratio = limit / ( prop + proj );
			prop = Math.Max( prop * ratio, minLen );
			proj = Math.Max( proj * ratio, minLen );
			// Floating-point slack: keep the pair inside the case before conversion.
			while ( prop + proj > limit + 0.0001f && ( prop > minLen || proj > minLen ) )
			{
				if ( prop >= proj && prop > minLen ) prop = Math.Max( minLen, prop - 0.01f );
				else if ( proj > minLen ) proj = Math.Max( minLen, proj - 0.01f );
				else break;
			}
		}
		_tool.PropLengthCm = prop;
		_tool.ProjLengthCm = proj;
	}

	/// <summary>Largest filler (or HP cavity) volume this weapon/round accepts for a loadout.</summary>
	double MaxFillerVolumeFor( string weaponId, string roundType, AceAmmoLoadout loadout )
	{
		if ( string.IsNullOrEmpty( weaponId ) || loadout == null ) return 0.0;
		bool cavity = roundType == AceDamageRoundTypes.HP;
		if ( !cavity && !AceLoadoutRules.IsFillerRound( roundType ) ) return 0.0;
		AceDamageRoundData data = AceInfo.ConvertRound( weaponId, roundType, loadout.ToInput() );
		if ( data == null ) return 0.0;
		return cavity ? data.MaxCavVol : data.MaxFillerVol;
	}

	/// <summary>
	/// Keeps the same fraction of the maximum filler when the weapon changes, so a value
	/// picked for a 30mm shell does not silently become a 30mm-sized explosion inside a
	/// 406mm shell. Upstream ACE only clamps the value down, so a small value persisted
	/// across calibers and every HE round felt the same.
	/// </summary>
	void RescaleFiller( double oldMax )
	{
		if ( _tool == null || oldMax <= 0.0001 ) return;
		double newMax = MaxFillerVolumeFor( _tool.CrateWeaponId, _tool.RoundType, _tool.CurrentLoadout() );
		if ( newMax <= 0.0001 ) return;
		double fraction = Math.Clamp( _tool.FillerVolume / oldMax, 0.0, 1.0 );
		_tool.FillerVolume = (float)( fraction * newMax );
	}

	void EnsureMissileAmmoConfig( AceMissileSpec spec )
	{
		if ( spec == null || _tool == null ) return;

		bool guidanceOk = false;
		if ( spec.GuidanceNames != null )
		{
			for ( int i = 0; i < spec.GuidanceNames.Length; i++ )
				if ( spec.GuidanceNames[i] == _tool.CrateGuidance ) { guidanceOk = true; break; }
		}
		if ( !guidanceOk )
		{
			_tool.CrateGuidance = "Dumb";
			if ( spec.GuidanceNames != null )
			{
				bool hasDumb = false;
				for ( int i = 0; i < spec.GuidanceNames.Length; i++ )
					if ( spec.GuidanceNames[i] == "Dumb" ) { hasDumb = true; break; }
				if ( !hasDumb && spec.GuidanceNames.Length > 0 ) _tool.CrateGuidance = spec.GuidanceNames[0];
			}
		}

		bool fuseOk = false;
		if ( spec.FuseNames != null )
		{
			for ( int i = 0; i < spec.FuseNames.Length; i++ )
				if ( spec.FuseNames[i] == _tool.CrateFuse ) { fuseOk = true; break; }
		}
		if ( !fuseOk )
		{
			_tool.CrateFuse = "Contact";
			if ( spec.FuseNames != null )
			{
				bool hasContact = false;
				for ( int i = 0; i < spec.FuseNames.Length; i++ )
					if ( spec.FuseNames[i] == "Contact" ) { hasContact = true; break; }
				if ( !hasContact && spec.FuseNames.Length > 0 ) _tool.CrateFuse = spec.FuseNames[0];
			}
		}
	}

	void LoadSelectionFromTool()
	{
		if ( _tool == null ) return;
		EnsureCrateConfig();

		if ( _tool.SpawnKind == 2 )
		{
			_kind = "crate";
			return;
		}
		if ( _tool.SpawnKind == 3 )
		{
			AceMissileSpec spec = AceMissileDatabase.Find( _tool.MissileId );
			if ( spec == null ) spec = FirstMissile();
			if ( spec != null )
			{
				_kind = "missile";
				_missileId = spec.Id;
				_tool.MissileId = spec.Id;
				EnsureSelectedRack( spec );
				return;
			}
		}

		if ( _tool.SpawnKind == 4 )
		{
			AceEngineSpec engine = AceEngineDatabase.Find( _tool.EngineId );
			if ( engine == null && AceEngineDatabase.Engines.Length > 0 ) engine = AceEngineDatabase.Engines[0];
			if ( engine != null )
			{
				_kind = "engine";
				_engineId = engine.Id;
				_tool.EngineId = engine.Id;
				return;
			}
		}
		if ( _tool.SpawnKind == 5 )
		{
			AceGearboxSpec gearbox = AceGearboxDatabase.Find( _tool.GearboxId );
			if ( gearbox == null && AceGearboxDatabase.Gearboxes.Length > 0 ) gearbox = AceGearboxDatabase.Gearboxes[0];
			if ( gearbox != null )
			{
				_kind = "gearbox";
				_gearboxId = gearbox.Id;
				_tool.GearboxId = gearbox.Id;
				return;
			}
		}
		if ( _tool.SpawnKind == 6 )
		{
			_kind = "fueltank";
			_tool.FuelTankLengthIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankLengthIn );
			_tool.FuelTankWidthIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankWidthIn );
			_tool.FuelTankHeightIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankHeightIn );
			if ( !AceFuelTankComponent.IsValidFuelType( _tool.FuelTankFuelType ) ) _tool.FuelTankFuelType = "Petrol";
			return;
		}

		AceGunData fallback = AceGunDatabase.Get( _tool.GunId );
		if ( fallback == null ) fallback = FirstGun();
		_kind = "gun";
		_tool.SpawnKind = 1;
		if ( fallback != null )
		{
			_gunId = fallback.Id;
			_tool.GunId = fallback.Id;
		}
	}

	string RoundGroupKey( string roundType )
	{
		if ( roundType == "HE" || roundType == "HESH" || roundType == "HEAT" || roundType == "HEATFS" || roundType == "THEAT" || roundType == "THEATFS" )
			return "he";
		return "ap";
	}

	string RoundGroupLabel( string key )
	{
		return key == "he" ? "High Explosive Rounds" : "Armor Piercing Rounds";
	}

	List<string> RoundsInGroup( string key )
	{
		var list = new List<string>();
		for ( int i = 0; i < AceInfo.RuntimeRoundOrder.Length; i++ )
		{
			string type = AceInfo.RuntimeRoundOrder[i];
			if ( !AceInfo.IsRuntimeRound( type ) ) continue;
			if ( RoundGroupKey( type ) == key ) list.Add( type );
		}
		return list;
	}

	void OpenSelectionPath()
	{
		if ( _kind == "gun" )
		{
			_open["root:guns"] = true;
			AceGunData data = AceGunDatabase.Get( _gunId );
			if ( data != null ) _open["class:" + data.GunClassId] = true;
		}
		else if ( _kind == "missile" )
		{
			_open["root:missiles"] = true;
			AceMissileSpec spec = AceMissileDatabase.Find( _missileId );
			if ( spec != null ) _open["mgroup:" + spec.GunClassId] = true;
		}
		else if ( _kind == "engine" )
		{
			_open["root:mobility"] = true;
			_open["mob:engines"] = true;
			AceEngineSpec engine = AceEngineDatabase.Find( _engineId );
			if ( engine != null ) _open["enginecat:" + engine.Category] = true;
		}
		else if ( _kind == "gearbox" )
		{
			_open["root:mobility"] = true;
			_open["mob:gearboxes"] = true;
			AceGearboxSpec gearbox = AceGearboxDatabase.Find( _gearboxId );
			if ( gearbox != null ) _open["gearboxcat:" + gearbox.Category] = true;
		}
		else if ( _kind == "fueltank" )
		{
			_open["root:mobility"] = true;
		}
		else if ( _kind == "options" )
		{
			_open["root:options"] = true;
		}
		else
		{
			_open["root:ammo"] = true;
			_open["roundgroup:" + RoundGroupKey( _tool.RoundType )] = true;
		}
	}

	void SelectGun( string gunId )
	{
		AceGunData data = AceGunDatabase.Get( gunId );
		if ( data == null || _tool == null ) return;

		_kind = "gun";
		_gunId = data.Id;
		_tool.SpawnKind = 1;
		_tool.GunId = data.Id;
		OpenSelectionPath();
		AceLog.Info( $"AceArmory: selected gun '{data.Id}' ({data.Name})" );
		// The clicked row is already on screen; re-revealing it would scroll it to the
		// top and yank the tree around. Only the initial Bind reveals the selection.
		RebuildTree( false );
		RebuildDetails();
	}

	void SelectMissile( string missileId )
	{
		AceMissileSpec spec = AceMissileDatabase.Find( missileId );
		if ( spec == null || _tool == null ) return;

		_kind = "missile";
		_missileId = spec.Id;
		_tool.SpawnKind = 3;
		_tool.MissileId = spec.Id;
		_tool.RackId = "";
		EnsureSelectedRack( spec );
		OpenSelectionPath();
		AceLog.Info( $"AceArmory: selected missile '{spec.Id}' ({spec.Name}) rack={_tool.RackId}" );
		RebuildTree( false );
		RebuildDetails();
	}

	/// <summary>Keeps _tool.RackId on a rack the selected missile may actually ride.</summary>
	void EnsureSelectedRack( AceMissileSpec spec )
	{
		if ( spec == null || _tool == null ) return;
		List<string> racks = AceWeaponCatalog.RackIdsForMissile( spec );
		if ( racks.Count == 0 ) { _tool.RackId = ""; return; }
		if ( string.IsNullOrEmpty( _tool.RackId ) || !racks.Contains( _tool.RackId ) )
			_tool.RackId = string.IsNullOrEmpty( spec.DefaultRack ) ? racks[0] : spec.DefaultRack;
	}

	void ChangeRack( string rackId )
	{
		if ( _tool == null ) return;
		AceMissileSpec spec = AceMissileDatabase.Find( _missileId );
		if ( spec == null ) return;
		List<string> racks = AceWeaponCatalog.RackIdsForMissile( spec );
		if ( string.IsNullOrEmpty( rackId ) || !racks.Contains( rackId ) ) return;
		_tool.RackId = rackId;
		AceLog.Info( $"AceArmory: missile '{spec.Id}' rack = '{rackId}' ({AceWeaponCatalog.RackOptionTitle( rackId )})" );
		RebuildDetailsKeepScroll();
	}

	void SelectRound( string roundType )
	{
		if ( _tool == null ) return;
		string wanted = string.IsNullOrEmpty( roundType ) ? "AP" : roundType;
		bool roundChanged = _tool.RoundType != wanted;
		_kind = "crate";
		_tool.SpawnKind = 2;
		_tool.RoundType = wanted;
		if ( roundChanged ) ResetRoundLoadout();
		EnsureCrateConfig();
		OpenSelectionPath();
		AceLog.Info( $"AceArmory: selected round '{_tool.RoundType}' for crate weapon '{_tool.CrateWeaponId}'" );
		RebuildTree( false );
		RebuildDetails();
	}

	/// <summary>Drops the previous round type's slider values while keeping shared lengths.</summary>
	void ResetRoundLoadout()
	{
		if ( _tool == null ) return;
		AceAmmoLoadout loadout = _tool.CurrentLoadout();
		AceLoadoutRules.ResetRoundSpecific( loadout, _tool.RoundType );
		_tool.ApplyLoadout( loadout );
		ClampLoadoutToWeapon();
	}

	void ChangeCrateWeapon( string weaponId )
	{
		if ( _tool == null ) return;
		if ( !AceInfo.IsWeaponRoundAllowed( weaponId, _tool.RoundType ) )
		{
			AceLog.Warning( $"AceArmory: round '{_tool.RoundType}' is not allowed for '{weaponId}'" );
			return;
		}
		if ( _tool.CrateWeaponId == weaponId ) return;
		double oldMaxFiller = MaxFillerVolumeFor( _tool.CrateWeaponId, _tool.RoundType, _tool.CurrentLoadout() );
		_tool.CrateWeaponId = weaponId;
		ClampLoadoutToWeapon();
		RescaleFiller( oldMaxFiller );
		AceMissileSpec missile = CratesConfiguredMissile();
		if ( missile != null ) EnsureMissileAmmoConfig( missile );
		EnsureCrateFitsRound();
		AceLog.Info( $"AceArmory: crate weapon = '{weaponId}' ({AceWeaponCatalog.CategoryOf( weaponId )} {AceWeaponCatalog.FormatCaliber( AceWeaponCatalog.CaliberCmOf( weaponId ) )}) round={_tool.RoundType}" );
		RebuildDetailsKeepScroll();
	}

	void ChangeCrateCategory( string categoryId )
	{
		if ( _tool == null ) return;
		AceWeaponChoice choice = AceWeaponCatalog.FirstInCategory( _tool.RoundType, categoryId );
		if ( choice == null )
		{
			AceLog.Warning( $"AceArmory: no '{categoryId}' weapon allows round '{_tool.RoundType}'" );
			return;
		}
		_tool.CrateWeaponId = choice.Id;
		ClampLoadoutToWeapon();
		AceMissileSpec missile = CratesConfiguredMissile();
		if ( missile != null ) EnsureMissileAmmoConfig( missile );
		EnsureCrateFitsRound();
		AceLog.Info( $"AceArmory: crate category = '{categoryId}' -> weapon '{choice.Id}' ({AceWeaponCatalog.FormatCaliber( choice.CaliberCm )}) round={_tool.RoundType}" );
		RebuildDetailsKeepScroll();
	}

	void ChangeGuidance( string guidance )
	{
		if ( _tool == null ) return;
		_tool.CrateGuidance = guidance ?? "Dumb";
		AceLog.Info( "AceArmory: missile ammo guidance = " + _tool.CrateGuidance );
	}

	void ChangeFuse( string fuse )
	{
		if ( _tool == null ) return;
		_tool.CrateFuse = fuse ?? "Contact";
		AceLog.Info( "AceArmory: crate ammo fuse = " + _tool.CrateFuse );
		RebuildDetailsKeepScroll();
	}

	// --------------------------------------------------------------------- tree

	bool IsOpen( string key )
	{
		return _open.TryGetValue( key, out bool open ) && open;
	}

	void ToggleFolder( string key )
	{
		_open[key] = !IsOpen( key );
		RebuildTree( false );
	}

	void BuildShell()
	{
		_treePane = AddChild<AceSlowScrollPanel>( "pane tree-pane" );
		if ( _treePane != null ) _treePane.WheelScale = 0.4f;
		_detailPane = AddChild<Panel>( "pane detail-pane" );
	}

	void RebuildTree( bool reveal )
	{
		if ( _treePane == null || !_treePane.IsValid() ) return;

		// Rebuilding the rows can clamp/reset the pane's scroll. Keep the user's spot
		// unless we're explicitly revealing a selection (initial bind).
		Vector2 keep = _treePane.ScrollOffset;
		_treeRowIndex = 0;
		_selectedRowIndex = -1;
		_treePane.DeleteChildren( true );

		BuildGunsBranch();
		BuildMissilesBranch();
		BuildAmmoBranch();
		BuildMobilityBranch();
		BuildOptionsBranch();

		if ( reveal && _selectedRowIndex >= 0 )
		{
			_treeRestorePending = false;
			_revealPending = true;
			_revealDelay = 2;
		}
		else
		{
			_revealPending = false;
			_treeRestorePending = true;
			_treeRestoreDelay = 2;
			_treeRestoreTarget = keep;
		}
	}

	void AddFolderRow( string key, string label, int depth, string icon, string tint )
	{
		bool open = IsOpen( key );
		Panel row = _treePane.AddChild<Panel>( "tree-row folder" + ( open ? " open" : "" ) );
		row.Style.PaddingLeft = TreeBasePad + depth * TreeIndent;
		AddTreeGuides( row, depth );

		AddIcon( row, "row-chevron", open ? "expand_more" : "chevron_right" );
		if ( !string.IsNullOrEmpty( icon ) )
		{
			Panel chip = row.AddChild<Panel>( "cat-icon " + tint );
			AddIcon( chip, "", icon );
		}

		AddLabel( row, "row-label", label );
		row.AddEventListener( "onclick", () => ToggleFolder( key ) );
		_treeRowIndex++;
	}

	void AddLeafRow( string label, int depth, string icon, bool selected, Action onClick )
	{
		Panel row = _treePane.AddChild<Panel>( "tree-row leaf" + ( selected ? " selected" : "" ) );
		row.Style.PaddingLeft = TreeBasePad + depth * TreeIndent;
		AddTreeGuides( row, depth );

		AddIcon( row, "row-icon", icon );
		AddLabel( row, "row-label", label );
		row.AddEventListener( "onclick", onClick );
		if ( selected ) _selectedRowIndex = _treeRowIndex;
		_treeRowIndex++;
	}

	/// <summary>
	/// Vertical tree guides: a row at depth d gets one line per ancestor level, in the
	/// 14px gutter left of that ancestor's children. Rows are contiguous 24px strips, so
	/// the lines join into one continuous guide from an expanded folder through its
	/// children (and grandchildren get their own deeper line too). Guide tiers cycle
	/// 1/2/3 so a root branch, a subfolder branch and a deeper category stay visually
	/// distinct without changing line width.
	/// </summary>
	void AddTreeGuides( Panel row, int depth )
	{
		if ( row == null || depth <= 0 ) return;
		for ( int c = 1; c <= depth; c++ )
		{
			int tier = ( ( c - 1 ) % 3 ) + 1;
			Panel guide = row.AddChild<Panel>( "tree-guide guide-" + tier );
			if ( guide != null ) guide.Style.Left = c * TreeIndent - 2f;
		}
	}

	int CountGunsInClass( string classId )
	{
		int count = 0;
		foreach ( AceGunData gun in AceGunDatabase.All() )
		{
			if ( gun != null && gun.GunClassId == classId ) count++;
		}
		return count;
	}

	void BuildGunsBranch()
	{
		AddFolderRow( "root:guns", "Guns", 0, "gps_fixed", "guns" );
		if ( !IsOpen( "root:guns" ) ) return;

		// Categories are ordered by their smallest calibre; guns inside each
		// category are calibre-ascending so the tree reads as a progression.
		List<string> categories = AceWeaponCatalog.GunCategoriesByCaliber();
		for ( int c = 0; c < categories.Count; c++ )
		{
			string classId = categories[c];
			AddFolderRow( "class:" + classId, AceWeaponCatalog.CategoryLabel( classId ), 1, "", "" );
			if ( !IsOpen( "class:" + classId ) ) continue;

			List<AceWeaponChoice> guns = AceWeaponCatalog.GunsInCategory( classId );
			for ( int i = 0; i < guns.Count; i++ )
			{
				AceWeaponChoice choice = guns[i];
				string gunId = choice.Id;
				bool selected = _kind == "gun" && _gunId == gunId;
				AddLeafRow( choice.Name, 2, "gps_fixed", selected, () => SelectGun( gunId ) );
			}
		}
	}

	string MissileGroupLabel( string groupId )
	{
		if ( groupId == "AAM" ) return "[AAM] Air-to-Air";
		if ( groupId == "SAM" ) return "[SAM] Surface-to-Air";
		if ( groupId == "ATGM" ) return "[ATGM] Anti-Tank Guided";
		if ( groupId == "ASM" ) return "[ASM] Air-to-Surface";
		if ( groupId == "ARTY" ) return "[ARTY] Artillery Rockets";
		if ( groupId == "BOMB" ) return "[BOMB] Bombs";
		if ( groupId == "GBU" ) return "[GBU] Guided Bombs";
		if ( groupId == "NAV" ) return "[NAV] Naval";
		if ( groupId == "mNAV" ) return "[mNAV] Mini Naval";
		if ( groupId == "FFAR" ) return "[FFAR] Folding-Fin Rockets";
		if ( groupId == "UAR" ) return "[UAR] Unguided";
		return "[" + groupId + "]";
	}

	bool HasMissileInGroup( string groupId )
	{
		for ( int i = 0; i < AceMissileDatabase.Missiles.Length; i++ )
		{
			AceMissileSpec spec = AceMissileDatabase.Missiles[i];
			if ( spec != null && spec.GunClassId == groupId ) return true;
		}
		return false;
	}

	void BuildMissilesBranch()
	{
		AddFolderRow( "root:missiles", "Missiles", 0, "rocket_launch", "missiles" );
		if ( !IsOpen( "root:missiles" ) ) return;

		// Groups and missiles are calibre-ordered (smallest first) too.
		List<string> groups = AceWeaponCatalog.MissileCategoriesByCaliber();
		for ( int g = 0; g < groups.Count; g++ )
		{
			string groupId = groups[g];
			AddFolderRow( "mgroup:" + groupId, MissileGroupLabel( groupId ), 1, "", "" );
			if ( !IsOpen( "mgroup:" + groupId ) ) continue;

			List<AceWeaponChoice> missiles = AceWeaponCatalog.MissilesInCategory( groupId );
			for ( int i = 0; i < missiles.Count; i++ )
			{
				AceWeaponChoice choice = missiles[i];
				string missileId = choice.Id;
				bool selected = _kind == "missile" && _missileId == missileId;
				AddLeafRow( choice.Name, 2, "rocket_launch", selected, () => SelectMissile( missileId ) );
			}
		}
	}

	void BuildAmmoBranch()
	{
		AddFolderRow( "root:ammo", "Ammo", 0, "inventory_2", "ammo" );
		if ( !IsOpen( "root:ammo" ) ) return;

		string[] groupKeys = new string[] { "ap", "he" };
		for ( int g = 0; g < groupKeys.Length; g++ )
		{
			string key = groupKeys[g];
			List<string> rounds = RoundsInGroup( key );
			if ( rounds.Count == 0 ) continue;

			AddFolderRow( "roundgroup:" + key, RoundGroupLabel( key ), 1, "", "" );
			if ( !IsOpen( "roundgroup:" + key ) ) continue;

			for ( int i = 0; i < rounds.Count; i++ )
			{
				string type = rounds[i];
				bool selected = _kind == "crate" && _tool.RoundType == type;
				AddLeafRow( AceInfo.RoundCode( type ), 2, "inventory_2", selected, () => SelectRound( type ) );
			}
		}
	}

	// ---- mobility branch (ACE Menu Engines / Gearboxes / Fuel Tanks)

	void BuildMobilityBranch()
	{
		AddFolderRow( "root:mobility", "Mobility", 0, "directions_car", "mobility" );
		if ( !IsOpen( "root:mobility" ) ) return;

		// Engines: one row per engine, grouped by the ACE category (B4/B6/V8/...).
		AddFolderRow( "mob:engines", "Engines", 1, "", "" );
		if ( IsOpen( "mob:engines" ) )
		{
			List<string> engineCats = new List<string>();
			for ( int i = 0; i < AceEngineDatabase.Engines.Length; i++ )
			{
				string cat = AceEngineDatabase.Engines[i].Category ?? "";
				if ( !engineCats.Contains( cat ) ) engineCats.Add( cat );
			}
			for ( int c = 0; c < engineCats.Count; c++ )
			{
				string cat = engineCats[c];
				AddFolderRow( "enginecat:" + cat, cat, 2, "", "" );
				if ( !IsOpen( "enginecat:" + cat ) ) continue;
				for ( int i = 0; i < AceEngineDatabase.Engines.Length; i++ )
				{
					AceEngineSpec engine = AceEngineDatabase.Engines[i];
					if ( ( engine.Category ?? "" ) != cat ) continue;
					string engineId = engine.Id;
					bool selected = _kind == "engine" && _engineId == engineId;
					AddLeafRow( engine.Name, 3, "settings", selected, () => SelectEngine( engineId ) );
				}
			}
		}

		// Gearboxes: grouped by ACE category (4-Speed, Automatic, CVT, ...).
		AddFolderRow( "mob:gearboxes", "Gearboxes", 1, "", "" );
		if ( IsOpen( "mob:gearboxes" ) )
		{
			List<string> gearCats = new List<string>();
			for ( int i = 0; i < AceGearboxDatabase.Gearboxes.Length; i++ )
			{
				string cat = AceGearboxDatabase.Gearboxes[i].Category ?? "";
				if ( !gearCats.Contains( cat ) ) gearCats.Add( cat );
			}
			for ( int c = 0; c < gearCats.Count; c++ )
			{
				string cat = gearCats[c];
				AddFolderRow( "gearboxcat:" + cat, cat, 2, "", "" );
				if ( !IsOpen( "gearboxcat:" + cat ) ) continue;
				for ( int i = 0; i < AceGearboxDatabase.Gearboxes.Length; i++ )
				{
					AceGearboxSpec gearbox = AceGearboxDatabase.Gearboxes[i];
					if ( ( gearbox.Category ?? "" ) != cat ) continue;
					string gearboxId = gearbox.Id;
					bool selected = _kind == "gearbox" && _gearboxId == gearboxId;
					AddLeafRow( gearbox.Name, 3, "settings", selected, () => SelectGearbox( gearboxId ) );
				}
			}
		}

		// Fuel Tanks: one config leaf like upstream's Mobility > Fuel Tanks node
		// (procedural fuel type + dimensions; no preset size list).
		bool tankSelected = _kind == "fueltank";
		AddLeafRow( "Fuel Tanks", 1, "local_gas_station", tankSelected, () => SelectFuelTank() );
	}

	void SelectEngine( string engineId )
	{
		AceEngineSpec spec = AceEngineDatabase.Find( engineId );
		if ( spec == null || _tool == null ) return;
		_kind = "engine";
		_engineId = spec.Id;
		_tool.SpawnKind = 4;
		_tool.EngineId = spec.Id;
		OpenSelectionPath();
		AceLog.Info( $"AceArmory: selected engine '{spec.Id}' ({spec.Name})" );
		RebuildTree( false );
		RebuildDetails();
	}

	void SelectGearbox( string gearboxId )
	{
		AceGearboxSpec spec = AceGearboxDatabase.Find( gearboxId );
		if ( spec == null || _tool == null ) return;
		bool same = _kind == "gearbox" && _gearboxId == spec.Id;
		if ( !same )
		{
			// Keep each gearbox's tune while switching between tree entries, like upstream's
			// per-id GearboxData cache; first selection starts from the ACE spec defaults.
			if ( _gbTune != null && !string.IsNullOrEmpty( _gbTuneId ) ) _gbTuneCache[_gbTuneId] = _gbTune.Serialize();
			string csv;
			if ( !_gbTuneCache.TryGetValue( spec.Id, out csv ) || string.IsNullOrWhiteSpace( csv ) )
				csv = AceGearboxTune.FromSpec( spec ).Serialize();
			_gbTune = AceGearboxTune.Parse( csv, spec );
			_gbTuneId = spec.Id;
			_tool.GearboxTuneCsv = _gbTune.Serialize();
			_tool.GearboxId = spec.Id;
		}
		else if ( _gbTune == null || _gbTuneId != spec.Id )
		{
			_gbTune = AceGearboxTune.Parse( _tool.GearboxTuneCsv, spec );
			_gbTuneId = spec.Id;
			_tool.GearboxTuneCsv = _gbTune.Serialize();
		}
		_kind = "gearbox";
		_gearboxId = spec.Id;
		_tool.SpawnKind = 5;
		OpenSelectionPath();
		AceLog.Info( $"AceArmory: selected gearbox '{spec.Id}' ({spec.Name}) tune='{_tool.GearboxTuneCsv}'" );
		RebuildTree( false );
		RebuildDetails();
	}

	void SelectFuelTank()
	{
		if ( _tool == null ) return;
		_kind = "fueltank";
		_tool.SpawnKind = 6;
		_tool.FuelTankLengthIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankLengthIn );
		_tool.FuelTankWidthIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankWidthIn );
		_tool.FuelTankHeightIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankHeightIn );
		if ( !AceFuelTankComponent.IsValidFuelType( _tool.FuelTankFuelType ) ) _tool.FuelTankFuelType = "Petrol";
		OpenSelectionPath();
		AceLog.Info( $"AceArmory: selected Fuel Tanks config ({_tool.FuelTankLengthIn:0.#}x{_tool.FuelTankWidthIn:0.#}x{_tool.FuelTankHeightIn:0.#}in {_tool.FuelTankFuelType})" );
		RebuildTree( false );
		RebuildDetails();
	}

	void ChangeFuelType( string fuelType )
	{
		if ( _tool == null ) return;
		if ( !AceFuelTankComponent.IsValidFuelType( fuelType ) ) return;
		if ( _tool.FuelTankFuelType == fuelType ) return;
		_tool.FuelTankFuelType = fuelType;
		AceLog.Info( $"AceArmory: fuel tank type = {fuelType}" );
		RefreshFuelTankStats();
	}

	void BuildEngineDetails()
	{
		AceEngineSpec spec = AceEngineDatabase.Find( _engineId );
		if ( spec == null ) return;
		AceEnginePerformance perf = AceEngineMath.CalcPerformance( spec.TorqueCurve, spec.TorqueNm, spec.IdleRpm, spec.LimitRpm );
		string meta = spec.Id + " · " + ( string.IsNullOrEmpty( spec.Category ) ? "Engine" : spec.Category ) + " · " + spec.FuelType;
		string desc = "Spawn, then link a fuel tank and a gearbox with RMB (the engine is the master). Wire Active and Throttle (0-100) to run it: Active is 0 by default, so an unwired engine stays off until a signal turns it on (and needs usable linked fuel).";
		AddIdentity( "mobility", "settings", spec.Name, meta, desc );

		Panel stats = _detailPane.AddChild<Panel>( "stats" );
		AddStatRow( stats, "Type", spec.EngineType + ( spec.IsTrans ? " (transaxial output)" : "" ) );
		AddStatRow( stats, "Peak power", perf.PeakPowerKw.ToString( "0.#" ) + " kW @ " + perf.PeakPowerRpm.ToString( "0" ) + " rpm" );
		AddStatRow( stats, "Peak torque", spec.TorqueNm.ToString( "0" ) + " Nm @ " + perf.PeakTorqueRpm.ToString( "0" ) + " rpm" );
		AddStatRow( stats, "Powerband", perf.PowerbandMinRpm.ToString( "0" ) + " - " + perf.PowerbandMaxRpm.ToString( "0" ) + " rpm" );
		AddStatRow( stats, "Idle / redline", spec.IdleRpm.ToString( "0" ) + " / " + spec.LimitRpm.ToString( "0" ) + " rpm" );
		AddStatRow( stats, "Flywheel", spec.FlywheelMassKg.ToString( "0.###" ) + " kg (inertia " + AceEngineMath.Inertia( spec ).ToString( "0.###" ) + ")" );
		AddStatRow( stats, "Mass", spec.WeightKg.ToString( "0.#" ) + " kg" );
		AddStatRow( stats, "Fuel", spec.FuelType );
		AddStatRow( stats, "Model", string.IsNullOrEmpty( spec.Model ) ? "-" : spec.Model );
		AddStatRow( stats, "Sound", string.IsNullOrEmpty( spec.Sound ) ? "-" : spec.Sound );
		AddLabel( _detailPane, "detail-note", "RMB: select the engine, then RMB a fuel tank or gearbox to link (hold E to unlink)." );
	}

	void BuildGearboxDetails()
	{
		AceGearboxSpec spec = AceGearboxDatabase.Find( _gearboxId );
		if ( spec == null || _tool == null ) return;
		if ( _gbTune == null || _gbTuneId != spec.Id )
		{
			_gbTune = AceGearboxTune.Parse( _tool.GearboxTuneCsv, spec );
			_gbTuneId = spec.Id;
		}
		// Normalise the stored tune (clamps/defaults) before drawing controls.
		_gbTune.Clamp( spec );
		_tool.GearboxTuneCsv = _gbTune.Serialize();
		_gbTuneCache[spec.Id] = _tool.GearboxTuneCsv;

		string kind = spec.Cvt ? "CVT" : spec.Automatic ? "Automatic" : spec.DoubleDiff ? "Double differential" : "Manual";
		string meta = spec.Id + " · " + ( string.IsNullOrEmpty( spec.Category ) ? "Gearbox" : spec.Category ) + " · " + kind;
		string desc = "Spawn, then link the engine to it and link wheel props (or another gearbox) to it with RMB. Place the engine's driveshaft nub at the gearbox input nub (input on top for inline, side for transaxial, end for T5/clutches) and put wheels in front of the output nubs (±45°); plain props only.";
		AddIdentity( "mobility", "settings", spec.Name, meta, desc );

		Panel stats = _detailPane.AddChild<Panel>( "stats" );
		AddStatRow( stats, "Kind", kind + ( spec.DoubleClutch ? " (dual clutch)" : "" ) + ( spec.Parentable ? " (parentable)" : "" ) );
		AddStatRow( stats, "Gears", spec.Gears.ToString() );
		AddStatRow( stats, "Max torque", spec.MaxTorqueNm.ToString( "0" ) + " Nm" );
		AddStatRow( stats, "Switch time", spec.SwitchSeconds.ToString( "0.##" ) + " s" );
		AddStatRow( stats, "Weight", spec.WeightKg.ToString( "0.#" ) + " kg" );
		_gbFinalLabel = AddStatRow( stats, "Final drive", "" );
		_gbRatiosLabel = AddStatRow( stats, "Ratios", "" );
		if ( spec.Automatic || spec.Cvt ) _gbReverseLabel = AddStatRow( stats, "Reverse", "" );
		if ( spec.Cvt ) _gbCvtLabel = AddStatRow( stats, "CVT target", "" );
		AddStatRow( stats, "Model", string.IsNullOrEmpty( spec.Model ) ? "-" : spec.Model );

		// Upgrade over the ACE Menu: per-gearbox ratio sliders (upstream ACE Menu has
		// Gear 1..N / Reverse / Final Drive / CVT RPM sliders + Invert Final drive).
		Panel tuneBlock = _detailPane.AddChild<Panel>( "detail-block" );
		AddLabel( tuneBlock, "mini-label", "Gearbox tune (ratios / final drive)" );
		if ( spec.Cvt )
		{
			AddGearSlider( tuneBlock, spec, -1, "Reverse ratio", _gbTune.ForwardRatios.Length > 1 ? _gbTune.ForwardRatios[1] : -0.1, v =>
			{
				if ( _gbTune.ForwardRatios.Length > 1 ) _gbTune.ForwardRatios[1] = v;
			} );
			AddGearSlider( tuneBlock, spec, -2, "Min target RPM", _gbTune.CvtMinRpm, v => { _gbTune.CvtMinRpm = v; } );
			AddGearSlider( tuneBlock, spec, -3, "Max target RPM", _gbTune.CvtMaxRpm, v => { _gbTune.CvtMaxRpm = v; } );
		}
		else
		{
			for ( int i = 0; i < _gbTune.ForwardRatios.Length; i++ )
			{
				int gi = i;
				AddGearSlider( tuneBlock, spec, gi, "Gear " + ( gi + 1 ) + " ratio", _gbTune.ForwardRatios[gi], v =>
				{
					if ( gi >= 0 && gi < _gbTune.ForwardRatios.Length ) _gbTune.ForwardRatios[gi] = v;
				} );
			}
			if ( spec.Automatic )
				AddGearSlider( tuneBlock, spec, -1, "Reverse ratio (gear " + ( spec.Gears + 1 ) + ")", _gbTune.ReverseRatio, v => { _gbTune.ReverseRatio = v; } );
		}
		AddGearSlider( tuneBlock, spec, -4, "Final drive", _gbTune.FinalDrive, v => { _gbTune.FinalDrive = v; } );
		AddLabel( _detailPane, "detail-note", "LMB spawns the gearbox with this tune; LMB an existing gearbox of the same model updates its ratios in place. Negative figures reverse; Final drive multiplies every gear ratio. ACE default: " + RatiosSummary( spec ) + " / final " + spec.FinalDrive.ToString( "0.##" ) + "." );
		AddLabel( _detailPane, "detail-note", "RMB: select the gearbox, then RMB the engine (engine is master) or a plain wheel prop / nested gearbox. Wire Gear (or Gear Up/Down), Clutch and Brake." );
		RefreshGearTuneStats( spec );
	}

	/// <summary>
	/// One tuned ratio/final-drive/CVT slider; range matches upstream's Gear sliders (-2..2, CVT RPM 1..20000).
	/// Dragging snaps to the slider step; clicking the value lets the player type a finer number
	/// (clamped by the tune, not snapped to the step), and SyncGearSliders keeps the handle in sync.
	/// </summary>
	void AddGearSlider( Panel parent, AceGearboxSpec spec, int slot, string label, double value, Action<double> apply )
	{
		bool cvtRpm = slot == -2 || slot == -3;
		float min = cvtRpm ? 1f : -2f;
		float max = cvtRpm ? 20000f : 2f;
		float step = cvtRpm ? 50f : 0.01f;
		string unit = cvtRpm ? "rpm" : "";
		string format = "0.######";

		Panel field = parent.AddChild<Panel>( "slider-field" );
		Panel head = field.AddChild<Panel>( "slider-head" );
		AddLabel( head, "slider-name", label );

		SliderControl slider = field.AddChild<SliderControl>( "slider-control" );
		if ( slider == null ) return;
		float initial = Math.Clamp( (float)value, min, max );
		slider.Min = min;
		slider.Max = max;
		slider.Step = step;
		slider.Value = initial;
		slider.ShowTextEntry = false;
		slider.ShowRange = false;
		slider.ShowValueTooltip = false;

		AceInlineNumber readout = AddNumberReadout( head );
		if ( readout != null )
		{
			readout.Setup( initial, FormatSliderValue( initial, unit, format ), min, max, false, "0.######" );
			readout.OnApply = v =>
			{
				if ( _tool == null || _gbTune == null ) return;
				apply( v );
				_gbTune.Clamp( spec );
				_tool.GearboxTuneCsv = _gbTune.Serialize();
				_gbTuneCache[spec.Id] = _tool.GearboxTuneCsv;
				RefreshGearTuneStats( spec );
				SyncGearSliders( spec );
			};
		}

		slider.OnValueChanged = v =>
		{
			if ( _tool == null || _gbTune == null ) return;
			float snapped = SnapSlider( v, min, max, step );
			apply( snapped );
			_gbTune.Clamp( spec );
			_tool.GearboxTuneCsv = _gbTune.Serialize();
			_gbTuneCache[spec.Id] = _tool.GearboxTuneCsv;
			RefreshGearTuneStats( spec );
			SyncGearSliders( spec );
		};
		_gbSliders.Add( slider );
		_gbSliderReadouts.Add( readout );
		_gbSliderSlots.Add( slot );
	}

	/// <summary>Current tuned value for a slider slot (used to push clamp/coupling results back into the controls).</summary>
	double GearTuneValue( AceGearboxSpec spec, int slot )
	{
		if ( _gbTune == null ) return 0.0;
		if ( slot >= 0 ) return slot < _gbTune.ForwardRatios.Length ? _gbTune.ForwardRatios[slot] : 0.0;
		if ( slot == -1 )
		{
			if ( spec != null && spec.Cvt ) return _gbTune.ForwardRatios.Length > 1 ? _gbTune.ForwardRatios[1] : 0.0;
			return _gbTune.ReverseRatio;
		}
		if ( slot == -2 ) return _gbTune.CvtMinRpm;
		if ( slot == -3 ) return _gbTune.CvtMaxRpm;
		if ( slot == -4 ) return _gbTune.FinalDrive;
		return 0.0;
	}

	/// <summary>Keeps slider handles and readouts aligned with the canonical tune after clamping/coupling (e.g. CVT min &lt; max).</summary>
	void SyncGearSliders( AceGearboxSpec spec )
	{
		for ( int i = 0; i < _gbSliders.Count; i++ )
		{
			SliderControl slider = _gbSliders[i];
			if ( slider == null || !slider.IsValid() ) continue;
			int slot = i < _gbSliderSlots.Count ? _gbSliderSlots[i] : 0;
			double actual = GearTuneValue( spec, slot );
			bool cvtRpm = slot == -2 || slot == -3;
			slider.Value = (float)actual;
			if ( i < _gbSliderReadouts.Count && _gbSliderReadouts[i] != null && _gbSliderReadouts[i].IsValid() )
				_gbSliderReadouts[i].SetValue( (float)actual, FormatSliderValue( (float)actual, cvtRpm ? "rpm" : "", "0.######" ) );
		}
	}

	void RefreshGearTuneStats( AceGearboxSpec spec )
	{
		if ( _gbTune == null || _tool == null ) return;
		if ( _gbFinalLabel != null ) SetLabelText( _gbFinalLabel, _gbTune.FinalDrive.ToString( "0.######" ) );
		if ( _gbRatiosLabel != null ) SetLabelText( _gbRatiosLabel, TunedRatiosSummary( spec, _gbTune ) );
		if ( _gbReverseLabel != null )
		{
			if ( spec.Cvt ) SetLabelText( _gbReverseLabel, ( _gbTune.ForwardRatios.Length > 1 ? _gbTune.ForwardRatios[1] : 0.0 ).ToString( "0.######" ) + " (gear 2)" );
			else if ( spec.Automatic ) SetLabelText( _gbReverseLabel, _gbTune.ReverseRatio.ToString( "0.######" ) + " (gear " + ( spec.Gears + 1 ) + ")" );
		}
		if ( _gbCvtLabel != null && spec.Cvt ) SetLabelText( _gbCvtLabel, _gbTune.CvtMinRpm.ToString( "0.######" ) + " - " + _gbTune.CvtMaxRpm.ToString( "0.######" ) + " rpm" );
	}

	string TunedRatiosSummary( AceGearboxSpec spec, AceGearboxTune tune )
	{
		if ( spec != null && spec.Cvt ) return "CVT (gear 1 computed)";
		if ( tune == null || tune.ForwardRatios == null || tune.ForwardRatios.Length == 0 ) return "pass-through (" + ( spec != null ? spec.NeutralRatio.ToString( "0.##" ) : "0" ) + ")";
		string text = "";
		for ( int i = 0; i < tune.ForwardRatios.Length; i++ )
		{
			if ( i > 0 ) text += " / ";
			text += tune.ForwardRatios[i].ToString( "0.######" );
		}
		return text;
	}

	/// <summary>Spec default ratios summary shown in the tune note (before any edits).</summary>
	string RatiosSummary( AceGearboxSpec spec )
	{
		if ( spec == null ) return "-";
		if ( spec.Cvt ) return "CVT (gear 1 computed)";
		if ( spec.ForwardRatios == null || spec.ForwardRatios.Length == 0 ) return "pass-through";
		string text = "";
		for ( int i = 0; i < spec.ForwardRatios.Length; i++ )
		{
			if ( i > 0 ) text += " / ";
			text += spec.ForwardRatios[i].ToString( "0.######" );
		}
		return text;
	}

	void BuildFuelTankDetails()
	{
		if ( _tool == null ) return;
		_tool.FuelTankLengthIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankLengthIn );
		_tool.FuelTankWidthIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankWidthIn );
		_tool.FuelTankHeightIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankHeightIn );
		if ( !AceFuelTankComponent.IsValidFuelType( _tool.FuelTankFuelType ) ) _tool.FuelTankFuelType = "Petrol";
		string fuelType = _tool.FuelTankFuelType;
		string dims = AceFuelMath.DimensionLabel( _tool.FuelTankLengthIn, _tool.FuelTankWidthIn, _tool.FuelTankHeightIn );

		AddIdentity( "mobility", "local_gas_station", "Fuel Tank Config", "Procedural tank · Box · " + fuelType + " · " + dims,
			"Adjust like a Crate Config: fuel type + X:Y:Z dimensions in inches (5-250, default 10x10x10). LMB spawns the tank; LMB an existing fuel tank updates it in place, keeping its fill level and unlinking engines if the fuel type changes." );

		// Fuel type: upstream acf_fueltank lists every ACE.FuelDensity key.
		AddDropdown( _detailPane, "Fuel type", new List<string> { "Petrol", "Diesel", "Electric" },
			new List<string> { "Petrol (0.745 kg/L)", "Diesel (0.832 kg/L)", "Electric (Li-ion battery, capacity in kWh)" },
			fuelType, ChangeFuelType );

		Panel dimsBlock = _detailPane.AddChild<Panel>( "detail-block" );
		AddLabel( dimsBlock, "mini-label", "Tank dimensions" );
		AddSlider( dimsBlock, "Length", "in", 5f, 250f, 0.5f, _tool.FuelTankLengthIn, v =>
		{
			if ( _tool == null ) return;
			_tool.FuelTankLengthIn = AceFuelTankComponent.ClampDimension( v );
			RefreshFuelTankStats();
		}, null, () => _tool != null ? _tool.FuelTankLengthIn : 5f );
		AddSlider( dimsBlock, "Width", "in", 5f, 250f, 0.5f, _tool.FuelTankWidthIn, v =>
		{
			if ( _tool == null ) return;
			_tool.FuelTankWidthIn = AceFuelTankComponent.ClampDimension( v );
			RefreshFuelTankStats();
		}, null, () => _tool != null ? _tool.FuelTankWidthIn : 5f );
		AddSlider( dimsBlock, "Height", "in", 5f, 250f, 0.5f, _tool.FuelTankHeightIn, v =>
		{
			if ( _tool == null ) return;
			_tool.FuelTankHeightIn = AceFuelTankComponent.ClampDimension( v );
			RefreshFuelTankStats();
		}, null, () => _tool != null ? _tool.FuelTankHeightIn : 5f );

		Panel stats = _detailPane.AddChild<Panel>( "stats" );
		_tankNameLabel = AddStatRow( stats, "Name", "" );
		_tankCapLabel = AddStatRow( stats, "Capacity", "" );
		_tankEmptyLabel = AddStatRow( stats, "Empty mass", "" );
		_tankFullLabel = AddStatRow( stats, "Full mass", "" );
		AddStatRow( stats, "Volume", AceFuelMath.BoxOuterVolumeIn3( _tool.FuelTankLengthIn, _tool.FuelTankWidthIn, _tool.FuelTankHeightIn ).ToString( "0.#" ) + " in3 (outer)" );
		AddStatRow( stats, "Shape", "Box" );
		AddLabel( _detailPane, "detail-note", "RMB: select the tank, then RMB the engine (or select the engine first, then the tank). Hold E to unlink. A tank feeds an engine only while it has fuel and is Active; the engine also needs an Active wire signal." );
		RefreshFuelTankStats();
	}

	void RefreshFuelTankStats()
	{
		if ( _tool == null ) return;
		AceFuelTankComponent.ClampDimension( _tool.FuelTankLengthIn );
		_tool.FuelTankLengthIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankLengthIn );
		_tool.FuelTankWidthIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankWidthIn );
		_tool.FuelTankHeightIn = AceFuelTankComponent.ClampDimension( _tool.FuelTankHeightIn );
		string fuelType = AceFuelTankComponent.IsValidFuelType( _tool.FuelTankFuelType ) ? _tool.FuelTankFuelType : "Petrol";
		bool electric = fuelType == "Electric";
		float l = _tool.FuelTankLengthIn;
		float w = _tool.FuelTankWidthIn;
		float h = _tool.FuelTankHeightIn;
		double inner = AceFuelMath.BoxInnerVolumeIn3( l, w, h );
		double innerLitres = inner * AceFuelMath.CuInchToLitre * AceFuelMath.TankVolumeMultiplier * AceFuelMath.CapacityRealism;
		double capacity = electric ? innerLitres * AceFuelMath.LiIonEnergyDensity : innerLitres;
		double emptyMass = AceFuelMath.BoxEmptyMassKg( l, w, h );
		double fuelMass = electric ? innerLitres * AceFuelMath.Density( "Electric" ) : innerLitres * AceFuelMath.Density( fuelType );
		string dims = AceFuelMath.DimensionLabel( l, w, h );
		string name = electric ? dims + " Li-Ion Battery" : fuelType + " " + dims + " Fuel Tank";
		if ( _tankNameLabel != null ) SetLabelText( _tankNameLabel, name );
		if ( _tankCapLabel != null ) SetLabelText( _tankCapLabel, capacity.ToString( "0.##" ) + ( electric ? " kWh" : " L" ) );
		if ( _tankEmptyLabel != null ) SetLabelText( _tankEmptyLabel, emptyMass.ToString( "0.##" ) + " kg" );
		if ( _tankFullLabel != null ) SetLabelText( _tankFullLabel, ( emptyMass + fuelMass ).ToString( "0.##" ) + " kg" );
	}

	// ------------------------------------------------------------------ Options
	// GMod ACE Menu > Settings: the tree holds only "Options" with two selectable
	// entries, Client and Server. Selecting either fills the detail pane with that
	// side's editable controls (the same select-then-edit pattern as Ammo), instead
	// of listing raw ON/OFF rows as tree buttons.

	void BuildOptionsBranch()
	{
		AddFolderRow( "root:options", "Options", 0, "settings", "options" );
		if ( !IsOpen( "root:options" ) ) return;

		AddLeafRow( "Client", 1, "person", _kind == "options" && _optionsSide == "client", () => SelectOptions( "client" ) );
		// AceServerConfig is host-local: a client's copy holds defaults, so showing
		// editable server settings there would lie about the host's configuration;
		// the Server entry stays selectable but its detail pane explains the limit.
		AddLeafRow( "Server", 1, Networking.IsHost ? "settings" : "lock", _kind == "options" && _optionsSide == "server", () => SelectOptions( "server" ) );
	}

	void SelectOptions( string side )
	{
		_kind = "options";
		_optionsSide = side == "client" ? "client" : "server";
		OpenSelectionPath();
		RebuildTree( false );
		RebuildDetails();
		AceLog.Info( $"AceArmory: opened Options > {_optionsSide}" );
	}

	/// <summary>Labelled checkbox row for a Client/Server option pane; clicking toggles and rebuilds the pane.</summary>
	void AddOptionToggle( Panel parent, string label, bool value, string note, Action toggle )
	{
		Panel field = parent.AddChild<Panel>( "options-field" );
		Panel row = AddClickable( field, "loadout-toggle" + ( value ? " checked" : "" ), () =>
		{
			toggle?.Invoke();
			RebuildDetailsKeepScroll();
		} );
		if ( row == null ) return;
		AddIcon( row, "loadout-toggle-box", value ? "check_box" : "check_box_outline_blank" );
		AddLabel( row, "loadout-toggle-label", label );
		if ( !string.IsNullOrEmpty( note ) ) AddLabel( field, "detail-note option-note", note );
	}

	void BuildOptionsDetails()
	{
		if ( _optionsSide == "client" ) BuildClientOptionsDetails();
		else BuildServerOptionsDetails();
	}

	void BuildClientOptionsDetails()
	{
		AceClientConfig client = AceClientConfig.Current;
		AddIdentity( "options", "person", "Client", "ACE client options · local to this client · applied live",
			"GMod ACE's ACE Menu > Settings > Client tab. These options only change what this client hears and renders; nothing is sent to the server. Values reset to defaults when the session ends." );

		Panel sounds = _detailPane.AddChild<Panel>( "detail-block" );
		AddLabel( sounds, "mini-label", "Sounds" );
		AddSlider( sounds, "Ambient overall sounds", "%", 0f, 100f, 5f, client.SoundVolume * 100f, v =>
		{
			client.SoundVolume = Math.Clamp( v / 100f, 0f, 1f );
			LogClientOptions( "volume" );
		}, "0", () => client.SoundVolume * 100f );
		AddLabel( sounds, "detail-note option-note", "Adjusts the volume of ACE sounds like explosions, penetrations, ricochets, etc. Engines and some mechanic sounds are not affected yet." );

		Panel effects = _detailPane.AddChild<Panel>( "detail-block" );
		AddLabel( effects, "mini-label", "Rendering" );
		AddOptionToggle( effects, "Allow lighting rendering", client.EnableLighting,
			"Enables lighting for explosions, muzzle flashes and rocket motors, increasing the immersion during combat. May impact performance and may not render properly on some map surfaces.",
			() =>
			{
				client.EnableLighting = !client.EnableLighting;
				LogClientOptions( "lighting" );
			} );
		AddOptionToggle( effects, "Draw mobility rope links", client.ShowMobilityRopes,
			"Shows the drivetrain links between linked engines, gearboxes and wheels.",
			() =>
			{
				client.ShowMobilityRopes = !client.ShowMobilityRopes;
				LogClientOptions( "ropes" );
			} );

		AddLabel( _detailPane, "detail-note", "Upstream's Allow tinnitus noise and Dupe Loader folder restore are not implemented in this port." );
	}

	void LogClientOptions( string key )
	{
		AceClientConfig client = AceClientConfig.Current;
		AceLog.Info( $"AceArmory: client option {key} (soundVolume={client.SoundVolume:0.##} lighting={client.EnableLighting} ropes={client.ShowMobilityRopes})" );
	}

	void BuildServerOptionsDetails()
	{
		AceServerConfig cfg = AceServerConfig.Current;
		AddIdentity( "options", "settings", "Server", "ACE server options · host-local · applied live",
			"GMod ACE's ACE Menu > Settings > Server tab. Only the host can change these; values apply to gameplay as soon as they change and reset when the session ends." );
		if ( !Networking.IsHost )
		{
			AddLabel( _detailPane, "detail-note", "Only the host can view or change server settings. A client's local copy holds defaults and is not synced with the host." );
			return;
		}

		Panel general = _detailPane.AddChild<Panel>( "detail-block" );
		AddLabel( general, "mini-label", "General" );
		AddOptionToggle( general, "Enable gunfire", cfg.GunFireEnabled,
			"Master switch for firing ACE weaponry.",
			() =>
			{
				cfg.GunFireEnabled = !cfg.GunFireEnabled;
				LogServerOptions( "gunfire" );
			} );
		AddOptionToggle( general, "Enable damage", cfg.DamageEnabled,
			"Master damage switch; when off, ACE fire is denied.",
			() =>
			{
				cfg.DamageEnabled = !cfg.DamageEnabled;
				LogServerOptions( "damage" );
			} );
		AddOptionToggle( general, "Enforce points budget", cfg.EnforcePointsBudget,
			"Rejects spawns whose contraption exceeds the points budget. When off, the budget is display-only.",
			() =>
			{
				cfg.EnforcePointsBudget = !cfg.EnforcePointsBudget;
				LogServerOptions( "points" );
			} );

		Panel scaling = _detailPane.AddChild<Panel>( "detail-block" );
		AddLabel( scaling, "mini-label", "Damage Scaling" );
		AddSlider( scaling, "Health multiplier", "×", 0.1f, 10f, 0.05f, (float)cfg.HealthMod, v =>
		{
			cfg.HealthMod = Math.Clamp( (double)v, 0.1, 10.0 );
			LogServerOptions( "health" );
		}, "0.00", () => (float)cfg.HealthMod );
		AddLabel( scaling, "detail-note option-note", "Global health multiplier for props whose armor stats are recalculated after the change." );
		AddSlider( scaling, "Armor multiplier", "×", 0.1f, 10f, 0.05f, (float)cfg.ArmorMod, v =>
		{
			cfg.ArmorMod = Math.Clamp( (double)v, 0.1, 10.0 );
			LogServerOptions( "armor" );
		}, "0.00", () => (float)cfg.ArmorMod );
		AddLabel( scaling, "detail-note option-note", "Global armor multiplier for props whose armor stats are recalculated after the change." );

		Panel debris = _detailPane.AddChild<Panel>( "detail-block" );
		AddLabel( debris, "mini-label", "Debris & Spalling" );
		AddOptionToggle( debris, "Enable spalling", cfg.SpallingEnabled,
			"Enables the creation of spall fragments from armor penetrations. Moderately performance intensive.",
			() =>
			{
				cfg.SpallingEnabled = !cfg.SpallingEnabled;
				LogServerOptions( "spalling" );
			} );
		AddSlider( debris, "Spalling multiplier", "×", 1f, 5f, 0.25f, (float)cfg.SpallingMultiplier, v =>
		{
			cfg.SpallingMultiplier = Math.Clamp( (double)v, 1.0, 5.0 );
			LogServerOptions( "spallmul" );
		}, "0.##", () => (float)cfg.SpallingMultiplier );
		AddLabel( debris, "detail-note option-note", "Multiplier for how much spalling is generated during impacts (clamped 1-5 in gun spalling)." );

		AddLabel( _detailPane, "detail-note", "Only the host-side options wired in this port are shown. The remaining upstream Server options (debris lifetime, explosions, legality checks, prop protection and damage protection) are not implemented yet." );
	}

	void LogServerOptions( string key )
	{
		AceServerConfig cfg = AceServerConfig.Current;
		AceLog.Info( $"AceArmory: server option {key} (gunfire={cfg.GunFireEnabled} damage={cfg.DamageEnabled} spalling={cfg.SpallingEnabled} spallx={cfg.SpallingMultiplier:0.##} points={cfg.EnforcePointsBudget} armorx={cfg.ArmorMod:0.##} healthx={cfg.HealthMod:0.##})" );
	}

	// ------------------------------------------------------------------ details

	void RebuildDetails()
	{
		RebuildDetailsInternal( false );
	}

	/// <summary>Category/calibre switches rebuild the detail controls but keep the user's scroll spot.</summary>
	void RebuildDetailsKeepScroll()
	{
		RebuildDetailsInternal( true );
	}

	void RebuildDetailsInternal( bool keepScroll )
	{
		if ( _detailPane == null || !_detailPane.IsValid() || _tool == null ) return;

		Vector2 keep = keepScroll && _detailPane.IsValid() ? _detailPane.ScrollOffset : Vector2.Zero;
		_detailPane.DeleteChildren( true );
		_selectScrollPending = false;
		_selectScrollList = null;
		_crateCapacity = null;
		_crateSpeed = null;
		_cratePen = null;
		_crateCost = null;
		_crateNoteBox = null;
		_crateNote = null;
		_crateMissileSpeed = null;
		_crateMissileSpeedRow = null;
		_loadoutSummary = null;
		_tracerToggle = null;
		_tracerToggleIcon = null;
		_tracerToggleLabel = null;
		_tracerToggleNote = null;
		_loadoutSliders.Clear();
		_syncingLoadout = false;
		_tankCapLabel = null;
		_tankEmptyLabel = null;
		_tankFullLabel = null;
		_tankNameLabel = null;
		_gbFinalLabel = null;
		_gbRatiosLabel = null;
		_gbReverseLabel = null;
		_gbCvtLabel = null;
		_gbSliders.Clear();
		_gbSliderReadouts.Clear();
		_gbSliderSlots.Clear();
		_numberReadouts.Clear();

		if ( _kind == "crate" ) BuildCrateDetails();
		else if ( _kind == "missile" ) BuildMissileDetails();
		else if ( _kind == "engine" ) BuildEngineDetails();
		else if ( _kind == "gearbox" ) BuildGearboxDetails();
		else if ( _kind == "fueltank" ) BuildFuelTankDetails();
		else if ( _kind == "options" ) BuildOptionsDetails();
		else BuildGunDetails();

		if ( keepScroll )
		{
			_detailRestorePending = true;
			_detailRestoreDelay = 2;
			_detailRestoreTarget = keep;
			_detailTopPending = false;
		}
		else
		{
			_detailTopPending = true;
			_detailTopDelay = 2;
			_detailRestorePending = false;
		}
	}

	void AddIdentity( string tint, string icon, string title, string meta, string desc )
	{
		Panel head = _detailPane.AddChild<Panel>( "detail-head" );
		Panel iconBox = head.AddChild<Panel>( "detail-icon " + tint );
		AddIcon( iconBox, "", icon );

		Panel titles = head.AddChild<Panel>( "detail-titles" );
		AddLabel( titles, "detail-title", title ?? "" );
		if ( !string.IsNullOrEmpty( meta ) ) AddLabel( titles, "detail-meta", meta );

		if ( !string.IsNullOrEmpty( desc ) )
			AddLabel( _detailPane, "detail-desc", desc );
	}

	Label AddStatRow( Panel stats, string name, string value )
	{
		Panel row = stats.AddChild<Panel>( "stat-row" );
		AddLabel( row, "stat-name", name );
		return AddLabel( row, "stat-value", value ?? "—" );
	}

	SliderControl AddSlider( Panel parent, string label, string unit, float min, float max, float step, float value, Action<float> onChanged, string format = null, Func<float> readBack = null )
	{
		Panel field = parent.AddChild<Panel>( "slider-field" );
		Panel head = field.AddChild<Panel>( "slider-head" );
		AddLabel( head, "slider-name", label );

		float initial = Math.Clamp( value, min, max );
		SliderControl slider = field.AddChild<SliderControl>( "slider-control" );
		if ( slider == null ) return null;

		slider.Min = min;
		slider.Max = max;
		slider.Step = step;
		slider.Value = initial;
		slider.ShowTextEntry = false;
		slider.ShowRange = false;
		slider.ShowValueTooltip = false;

		AceInlineNumber readout = AddNumberReadout( head );
		if ( readout != null )
		{
			readout.Setup( initial, FormatSliderValue( initial, unit, format ), min, max, false, "0.######" );
			// Typed values are intentionally not snapped to the slider step; apply, then read back
			// any rounding the callback did (e.g. fuel tank ClampDimension rounds to 0.1 in).
			readout.OnApply = v =>
			{
				float clamped = Math.Clamp( v, min, max );
				if ( onChanged != null ) onChanged( clamped );
				float actual = readBack != null ? readBack() : clamped;
				actual = Math.Clamp( actual, min, max );
				slider.Value = actual;
				if ( readout != null && readout.IsValid() ) readout.SetValue( actual, FormatSliderValue( actual, unit, format ) );
			};
		}

		slider.OnValueChanged = v =>
		{
			float snapped = SnapSlider( v, min, max, step );
			if ( onChanged != null ) onChanged( snapped );
			float actual = readBack != null ? readBack() : snapped;
			actual = Math.Clamp( actual, min, max );
			if ( readout != null && readout.IsValid() ) readout.SetValue( actual, FormatSliderValue( actual, unit, format ) );
		};
		return slider;
	}

	/// <summary>Creates one dynamic loadout slider row. Ranges/readouts are refreshed live from the converter.</summary>
	void AddLoadoutSlider( Panel parent, AceLoadoutSliderDef def )
	{
		AceLoadoutSliderRow row = new AceLoadoutSliderRow();
		row.Key = def.Key;
		row.Unit = def.Unit;
		row.Step = MathF.Max( def.Step, 0.001f );
		row.Decimals = def.Decimals;

		Panel field = parent.AddChild<Panel>( "slider-field loadout-field" );
		Panel head = field.AddChild<Panel>( "slider-head" );
		AddLabel( head, "slider-name", def.Title );

		AceInlineNumber readout = AddNumberReadout( head );
		if ( readout != null )
		{
			readout.Setup( 0f, "—", 0f, 1f, false, "0.######" );
			readout.OnApply = v =>
			{
				if ( _tool == null ) return;
				// HE filler distribution is shown as "first/second %" but stored as the second
				// share fraction; let the player type the percentage instead of 0.05..0.95.
				float typed = row.Unit == "alloc" ? v / 100f : v;
				float value = Math.Clamp( typed, row.Min, row.Max );
				ApplyLoadoutKey( row.Key, value );
				RefreshLoadout();
			};
		}
		row.Readout = readout;

		SliderControl slider = field.AddChild<SliderControl>( "slider-control" );
		row.Info = AddLabel( field, "slider-info", "" );
		if ( slider == null ) return;
		slider.ShowTextEntry = false;
		slider.ShowRange = false;
		slider.ShowValueTooltip = false;
		row.Slider = slider;
		slider.OnValueChanged = v =>
		{
			OnLoadoutSliderChanged( row, v );
		};
		_loadoutSliders.Add( row );
	}

	void OnLoadoutSliderChanged( AceLoadoutSliderRow row, float raw )
	{
		if ( _syncingLoadout || _tool == null || row == null ) return;
		float step = MathF.Max( row.Step, 0.001f );
		float value = MathF.Round( raw / step ) * step;
		value = Math.Clamp( value, row.Min, row.Max );
		ApplyLoadoutKey( row.Key, value );
		RefreshLoadout();
	}

	void ApplyLoadoutKey( string key, float value )
	{
		if ( _tool == null ) return;
		switch ( key )
		{
			case "prop": _tool.PropLengthCm = value; break;
			case "proj": _tool.ProjLengthCm = value; break;
			case "filler": _tool.FillerVolume = Math.Max( value, 0f ); break;
			case "subcal": _tool.SubCaliberMult = value; break;
			case "detdelay": _tool.DetDelaySeconds = Math.Clamp( value, 0f, 1f ); break;
			case "cone": _tool.ConeAngleDeg = Math.Max( value, 0f ); break;
			case "cone2": _tool.ConeAngle2Deg = Math.Max( value, 0f ); break;
			case "healloc": _tool.HEAllocation = Math.Clamp( value, 0.05f, 0.95f ); break;
		}
	}

	// Lightweight inline select (the stock DropDown popup cannot scroll a 100-item weapon
	// list and its Option type is not visible to script modules). Styled with the stock
	// light sheet palette; the option list stays inside the scrolling detail pane.
	void AddDropdown( Panel parent, string label, List<string> values, List<string> titles, string value, Action<string> onChanged )
	{
		Panel block = parent.AddChild<Panel>( "detail-block" );
		AddLabel( block, "mini-label", label );

		Panel select = block.AddChild<Panel>( "ace-select" );
		if ( select == null ) return;

		int selectedIndex = -1;
		for ( int i = 0; i < values.Count; i++ )
		{
			if ( values[i] == value ) { selectedIndex = i; break; }
		}
		string currentTitle = selectedIndex >= 0 && selectedIndex < titles.Count
			? titles[selectedIndex]
			: ( value ?? "" );

		Panel button = select.AddChild<Panel>( "ace-select-button" );
		Label valueLabel = AddLabel( button, "select-value", currentTitle );
		IconPanel arrow = AddIcon( button, "select-arrow", "expand_more" );
		AceSlowScrollPanel list = select.AddChild<AceSlowScrollPanel>( "ace-select-list hidden" );
		if ( list != null ) list.WheelScale = 0.25f;

		bool open = false;
		button.AddEventListener( "onclick", () =>
		{
			open = !open;
			list.SetClass( "hidden", !open );
			button.SetClass( "open", open );
			if ( arrow != null ) arrow.Text = open ? "expand_less" : "expand_more";
			if ( open && selectedIndex >= 0 )
			{
				_selectScrollPending = true;
				_selectScrollDelay = 2;
				_selectScrollIndex = selectedIndex;
				_selectScrollList = list;
			}
		} );

		for ( int i = 0; i < values.Count; i++ )
		{
			string optionValue = values[i];
			string optionTitle = i < titles.Count ? titles[i] : values[i];
			bool isSelected = i == selectedIndex;
			Panel row = AddClickable( list, "ace-select-option" + ( isSelected ? " selected" : "" ), () =>
			{
				if ( valueLabel != null ) valueLabel.Text = optionTitle;
				open = false;
				list.AddClass( "hidden" );
				button.RemoveClass( "open" );
				if ( arrow != null ) arrow.Text = "expand_more";
				if ( onChanged != null ) onChanged( optionValue );
			} );
			AddLabel( row, "row-label", optionTitle );
		}
	}

	// ---- gun details

	void BuildGunDetails()
	{
		AceGunData data = AceGunDatabase.Get( _gunId );
		if ( data == null ) return;

		AceGunClassData cls = data.GetClass();
		string className = cls != null ? ( cls.Name ?? cls.Id ) : ( data.ClassName ?? data.GunClassId );
		// Full description, not a summary: the detail pane scrolls, so nothing needs
		// to be cut off here.
		string desc = AceInfo.StripPlaceholder( data.Desc ?? "" );
		string meta = data.Id + " · " + data.CaliberCm.ToString( "0.#" ) + " cm · " + AceInfo.FormatMass( data.WeightKg );
		AddIdentity( "guns", "gps_fixed", data.Name ?? data.Id, meta, desc );

		Panel stats = _detailPane.AddChild<Panel>( "stats" );
		AddStatRow( stats, "Calibre", data.CaliberCm.ToString( "0.#" ) + " cm" );
		AddStatRow( stats, "Mass", AceInfo.FormatMass( data.WeightKg ) );
		AddStatRow( stats, "Class", className + " (" + data.GunClassId + ")" );
		AddStatRow( stats, "Year", data.Year.ToString() );
		if ( data.HasMagSize && data.MagSize > 1 )
			AddStatRow( stats, "Magazine", data.MagSize + " rds" );

		AddLabel( _detailPane, "detail-note", "Link an ammo crate: RMB the gun, then RMB the crate (hold E to unlink)." );
	}

	// ---- missile / rack details

	void BuildMissileDetails()
	{
		AceMissileSpec spec = AceMissileDatabase.Find( _missileId );
		if ( spec == null ) return;

		AceRackDef rack = AceRackDatabase.Find( spec.DefaultRack );
		string desc = ( spec.Desc ?? "" ).Replace( "\n", " " );
		string meta = spec.Id + " · " + spec.CaliberCm.ToString( "0.#" ) + " cm · " + AceInfo.FormatMass( spec.WeightKg );
		AddIdentity( "missiles", "rocket_launch", spec.Name ?? spec.Id, meta, desc );

		Panel stats = _detailPane.AddChild<Panel>( "stats" );
		AddStatRow( stats, "Calibre", spec.CaliberCm.ToString( "0.#" ) + " cm" );
		AddStatRow( stats, "Mass", AceInfo.FormatMass( spec.WeightKg ) );
		AddStatRow( stats, "Length", spec.LengthCm.ToString( "0.#" ) + " cm" );
		AddStatRow( stats, "Armour", spec.ArmourMm.ToString( "0.#" ) + " mm" );
		AddStatRow( stats, "Fuse time", spec.FuseTimeS.ToString( "0.#" ) + " s" );

		// Rack picker: a missile can ride several ACE racks; the chosen rack decides
		// the spawned prop (model, capacity, weight) and the RackId the rack uses.
		EnsureSelectedRack( spec );
		List<string> rackIds = AceWeaponCatalog.RackIdsForMissile( spec );
		if ( rackIds.Count > 0 )
		{
			var rackTitles = new List<string>();
			for ( int i = 0; i < rackIds.Count; i++ ) rackTitles.Add( AceWeaponCatalog.RackOptionTitle( rackIds[i] ) );
			AddDropdown( _detailPane, "Rack", rackIds, rackTitles, _tool != null ? _tool.RackId : spec.DefaultRack, ChangeRack );
			string chosenRack = _tool != null ? _tool.RackId : spec.DefaultRack;
			AceRackDef selectedRack = AceRackDatabase.Find( chosenRack );
			if ( selectedRack != null )
			{
				Panel rackStats = _detailPane.AddChild<Panel>( "stats" );
				AddStatRow( rackStats, "Capacity", Math.Max( selectedRack.MagSize, 1 ) + ( selectedRack.MagSize == 1 ? " missile" : " missiles" ) );
				AddStatRow( rackStats, "Rack mass", AceInfo.FormatMass( selectedRack.WeightKg ) );
				if ( !string.IsNullOrEmpty( selectedRack.Desc ) ) AddLabel( _detailPane, "detail-note", selectedRack.Desc );
			}
		}

		AddLabel( _detailPane, "detail-note", "Spawns empty. Link a crate to load; configure ammo in Crate Config." );
	}

	// ---- Crate Config details

	void BuildCrateDetails()
	{
		if ( _tool == null ) return;
		EnsureCrateConfig();

		AceMissileSpec missile = CratesConfiguredMissile();
		string round = _tool.RoundType ?? "AP";
		string weaponId = _tool.CrateWeaponId ?? "";
		string categoryId = AceWeaponCatalog.CategoryOf( weaponId );
		string weaponName = AceInfo.WeaponDisplayName( weaponId );

		AddIdentity( "ammo", "inventory_2", "Crate Config", "Round " + round + " · " + weaponName, "" );

		// Capacity warning/error banner sits above the crate dimensions so a
		// too-small crate is obvious before the user starts dragging sliders
		// (it used to sit below the stats, where it was easy to miss).
		_crateNoteBox = _detailPane.AddChild<Panel>( "crate-warning" );
		AddIcon( _crateNoteBox, "crate-warning-icon", "warning" );
		_crateNote = AddLabel( _crateNoteBox, "crate-warning-text", "" );
		_crateNoteBox.SetClass( "hidden", true );

		// Procedural crate dimensions (upstream Crate Config: X:Y:Z inches, 5-250).
		Panel dimsBlock = _detailPane.AddChild<Panel>( "detail-block" );
		AddLabel( dimsBlock, "mini-label", "Crate dimensions" );
		AddSlider( dimsBlock, "Length", "in", 5f, 250f, 0.5f, _tool.CrateLengthIn, v =>
		{
			if ( _tool == null ) return;
			_tool.CrateLengthIn = Math.Clamp( v, 5f, 250f );
			RefreshCrateStats();
		} );
		AddSlider( dimsBlock, "Width", "in", 5f, 250f, 0.5f, _tool.CrateWidthIn, v =>
		{
			if ( _tool == null ) return;
			_tool.CrateWidthIn = Math.Clamp( v, 5f, 250f );
			RefreshCrateStats();
		} );
		AddSlider( dimsBlock, "Height", "in", 5f, 250f, 0.5f, _tool.CrateHeightIn, v =>
		{
			if ( _tool == null ) return;
			_tool.CrateHeightIn = Math.Clamp( v, 5f, 250f );
			RefreshCrateStats();
		} );

		// Configured weapon = category -> calibre (upstream ACE two-dropdown flow).
		// Only categories/calibres that can fire the selected round are listed;
		// all lists are calibre-ascending.
		List<string> categories = AceWeaponCatalog.CategoriesForRound( round );
		if ( categories.Count > 0 )
		{
			if ( !categories.Contains( categoryId ) ) categoryId = categories[0];
			var categoryValues = new List<string>();
			var categoryTitles = new List<string>();
			for ( int i = 0; i < categories.Count; i++ )
			{
				categoryValues.Add( categories[i] );
				categoryTitles.Add( AceWeaponCatalog.CategoryLabel( categories[i] ) );
			}
			AddDropdown( _detailPane, "Category", categoryValues, categoryTitles, categoryId, ChangeCrateCategory );

			List<AceWeaponChoice> choices = AceWeaponCatalog.InCategory( round, categoryId );
			if ( choices.Count > 0 )
			{
				var caliberValues = new List<string>();
				for ( int i = 0; i < choices.Count; i++ ) caliberValues.Add( choices[i].Id );
				if ( HasMissileInGroup( categoryId ) )
				{
					// Missiles are picked by name, never by calibre: calibre grouping
					// collapsed distinct missiles sharing a diameter into one entry
					// (and showed gun-style mm labels that mean nothing for a missile).
					var missileTitles = new List<string>();
					for ( int i = 0; i < choices.Count; i++ ) missileTitles.Add( choices[i].Name );
					AddDropdown( _detailPane, "Missile", caliberValues, missileTitles, weaponId, ChangeCrateWeapon );
				}
				else
				{
					var caliberTitles = AceWeaponCatalog.CaliberOptionLabels( choices );
					AddDropdown( _detailPane, "Caliber", caliberValues, caliberTitles, weaponId, ChangeCrateWeapon );
				}
			}
		}

		// Gun ammo fuses: Contact/Timed/Radio/Optical live on the crate too
		// (adopted by the gun on link; APHE keeps its own det-delay slider below).
		if ( missile == null )
		{
			var gunFuseValues = new List<string> { "Contact", "Timed", "Radio", "Optical" };
			if ( !gunFuseValues.Contains( _tool.CrateFuse ) ) _tool.CrateFuse = "Contact";
			AddDropdown( _detailPane, "Fuse", gunFuseValues, gunFuseValues, _tool.CrateFuse, ChangeFuse );
			Panel gunFuseBlock = _detailPane.AddChild<Panel>( "detail-block" );
			AddLabel( gunFuseBlock, "mini-label", "Fuse settings" );
			string gunFuseSel = _tool.CrateFuse ?? "Contact";
			if ( gunFuseSel == "Timed" )
				AddSlider( gunFuseBlock, "Fuse time", "s", 0f, 120f, 0.5f, _tool.CrateFuseTimerSeconds, v => { if ( _tool != null ) _tool.CrateFuseTimerSeconds = v; } );
			if ( gunFuseSel == "Radio" || gunFuseSel == "Optical" )
				AddSlider( gunFuseBlock, gunFuseSel == "Radio" ? "Radio distance" : "Beam distance", "in", 0f, 6000f, 50f, _tool.CrateFuseDistanceInches, v => { if ( _tool != null ) _tool.CrateFuseDistanceInches = v; } );
		}

		// Missile ammo: guidance + fuse live on the crate (upstream Crate Config).
		if ( missile != null )
		{
			EnsureMissileAmmoConfig( missile );
			var guidanceValues = new List<string>();
			var guidanceTitles = new List<string>();
			if ( missile.GuidanceNames != null )
			{
				for ( int i = 0; i < missile.GuidanceNames.Length; i++ )
				{
					guidanceValues.Add( missile.GuidanceNames[i] );
					guidanceTitles.Add( missile.GuidanceNames[i] );
				}
			}
			if ( guidanceValues.Count > 0 )
				AddDropdown( _detailPane, "Guidance", guidanceValues, guidanceTitles, _tool.CrateGuidance, ChangeGuidance );

			var fuseValues = new List<string>();
			var fuseTitles = new List<string>();
			if ( missile.FuseNames != null )
			{
				for ( int i = 0; i < missile.FuseNames.Length; i++ )
				{
					fuseValues.Add( missile.FuseNames[i] );
					fuseTitles.Add( missile.FuseNames[i] );
				}
			}
			if ( fuseValues.Count > 0 )
				AddDropdown( _detailPane, "Fuse", fuseValues, fuseTitles, _tool.CrateFuse, ChangeFuse );

			// Per-fuse parameters: options appear/disappear with the selected fuse.
			Panel fuseBlock = _detailPane.AddChild<Panel>( "detail-block" );
			AddLabel( fuseBlock, "mini-label", "Fuse settings" );
			string fuseSel = _tool.CrateFuse ?? "Contact";
			if ( fuseSel == "Timed" )
				AddSlider( fuseBlock, "Fuse time", "s", 0f, 120f, 0.5f, _tool.CrateFuseTimerSeconds, v => { if ( _tool != null ) _tool.CrateFuseTimerSeconds = v; } );
			if ( fuseSel == "Radio" || fuseSel == "Optical" || fuseSel == "Overshoot" )
				AddSlider( fuseBlock, fuseSel == "Overshoot" ? "Overshoot radius" : ( fuseSel == "Radio" ? "Radio distance" : "Beam distance" ), "in", 0f, 6000f, 50f, _tool.CrateFuseDistanceInches, v => { if ( _tool != null ) _tool.CrateFuseDistanceInches = v; } );
			if ( fuseSel == "Altitude" )
				AddSlider( fuseBlock, "Detonation altitude", "in", 0f, 20000f, 100f, _tool.CrateFuseAltitudeInches, v => { if ( _tool != null ) _tool.CrateFuseAltitudeInches = v; } );
			if ( fuseSel == "Plunging" )
			{
				AddSlider( fuseBlock, "Probe depth", "in", 5f, 500f, 5f, _tool.CrateFusePlungeDepthInches, v => { if ( _tool != null ) _tool.CrateFusePlungeDepthInches = v; } );
				AddSlider( fuseBlock, "Plunge delay", "s", 0f, 2f, 0.05f, _tool.CrateFusePlungeDelaySeconds, v => { if ( _tool != null ) _tool.CrateFusePlungeDelaySeconds = v; } );
			}
			AddSlider( fuseBlock, "Fuse arming delay", "s", 0f, 5f, 0.05f, _tool.CrateFusePrimerSeconds, v => { if ( _tool != null ) _tool.CrateFusePrimerSeconds = v; } );
		}

		// Capacity + round ballistics computed from geometry/loadout.
		Panel stats = _detailPane.AddChild<Panel>( "stats" );
		_crateCapacity = AddStatRow( stats, "Capacity", "—" );
		_crateSpeed = AddStatRow( stats, "Muzzle velocity", "—" );
		Panel penRow = stats.AddChild<Panel>( "stat-row" );
		_cratePenName = AddLabel( penRow, "stat-name", "Max penetration" );
		_cratePen = AddLabel( penRow, "stat-value", "—" );
		_cratePen2Row = stats.AddChild<Panel>( "stat-row" );
		AddLabel( _cratePen2Row, "stat-name", "Penetration (2nd)" );
		_cratePen2 = AddLabel( _cratePen2Row, "stat-value", "—" );
		_cratePen2Row.SetClass( "hidden", true );
		_crateCost = AddStatRow( stats, "Base cost", "—" );
		_crateMissileSpeedRow = stats.AddChild<Panel>( "stat-row" );
		AddLabel( _crateMissileSpeedRow, "stat-name", "Missile top speed" );
		_crateMissileSpeed = AddLabel( _crateMissileSpeedRow, "stat-value", "—" );
		_crateMissileSpeedRow.SetClass( "hidden", true );

		// Ammo loadout (ACE Crate Config): the 1:1 per-round slider set. Ranges
		// and readouts are rebuilt live from the converter on every change.
		Panel loadout = _detailPane.AddChild<Panel>( "detail-block" );
		Panel loadoutHead = loadout.AddChild<Panel>( "loadout-head" );
		AddLabel( loadoutHead, "mini-label", "Ammo loadout" );
		if ( AceLoadoutRules.IsKineticPenRound( round ) )
		{
			Panel optimize = AddClickable( loadoutHead, "loadout-optimize", OptimizePenetration );
			AddLabel( optimize, "opt-label", "Max pen" );
		}
		_loadoutSummary = AddLabel( loadout, "loadout-summary", "" );
		AddTracerToggle( loadout );
		AceLoadoutSliderDef[] defs = AceLoadoutRules.ForRound( round );
		for ( int i = 0; i < defs.Length; i++ ) AddLoadoutSlider( loadout, defs[i] );

		RefreshLoadout();
	}

	/// <summary>Converts the current Crate Config loadout, mirrors ACE's clamps back to the sliders, and updates stats.</summary>
	void RefreshLoadout()
	{
		if ( _tool == null || _syncingLoadout ) return;
		string round = _tool.RoundType ?? "AP";
		string weaponId = _tool.CrateWeaponId ?? "";
		AceDamageGunDefinition definition = AceInfo.DefinitionForWeapon( weaponId );
		if ( definition == null )
		{
			SetCrateNote( "Crate unavailable: unknown weapon" );
			return;
		}

		if ( _tool.PropLengthCm < 0.01f ) _tool.PropLengthCm = 0.01f;
		if ( _tool.ProjLengthCm < 0.01f ) _tool.ProjLengthCm = 0.01f;
		if ( _tool.FillerVolume < 0f ) _tool.FillerVolume = 0f;
		if ( _tool.ConeAngleDeg < 0f ) _tool.ConeAngleDeg = 0f;
		if ( _tool.ConeAngle2Deg < 0f ) _tool.ConeAngle2Deg = 0f;
		bool theat = AceLoadoutRules.IsTheatRound( round );
		if ( theat ) _tool.HEAllocation = Math.Clamp( _tool.HEAllocation, 0.05f, 0.95f );

		AceDamageRoundData data = AceInfo.ConvertRound( weaponId, round, _tool.CurrentLoadout().ToInput() );
		if ( data == null )
		{
			SetCrateNote( "Crate unavailable: round conversion failed" );
			RefreshTracerToggle( null );
			RefreshCrateStats();
			return;
		}

		// Mirror the converter's clamps back into the tool so the sliders never lie.
		_tool.PropLengthCm = (float)data.PropLength;
		_tool.ProjLengthCm = (float)data.ProjLength;
		// Missile projectile length is NOT capped to the physical spec.LengthCm here.
		// Crate packing already uses the physical missile length/diameter (AceInfo /
		// AceAmmoCrate / EnsureCrateFitsRound), so the old crate-fit stopgap only
		// fought the projectile-length slider: it silently rewrote _tool.ProjLengthCm
		// to LengthCm (e.g. 161 cm for RW61) while the rows kept showing the converted
		// value (e.g. 193.1 cm), then snapped back as soon as any other slider fired.
		// The round may use its full MaxLengthCm; cover the inside with filler as usual.
		if ( round == AceDamageRoundTypes.HP ) _tool.FillerVolume = (float)data.CavVol;
		else if ( AceLoadoutRules.IsFillerRound( round ) ) _tool.FillerVolume = (float)data.FillerVol;
		if ( AceLoadoutRules.IsSubcaliberRound( round ) ) _tool.SubCaliberMult = (float)data.SCalMult;
		if ( round == AceDamageRoundTypes.APHE ) _tool.DetDelaySeconds = (float)data.DetDelay;
		if ( AceLoadoutRules.IsHeatRound( round ) )
		{
			_tool.ConeAngleDeg = (float)data.ConeAng;
			if ( theat )
			{
				_tool.ConeAngle2Deg = (float)data.ConeAng2;
				_tool.HEAllocation = Math.Clamp( (float)data.HEAllocation, 0.05f, 0.95f );
			}
		}

		_syncingLoadout = true;
		for ( int i = 0; i < _loadoutSliders.Count; i++ )
			FillLoadoutRow( _loadoutSliders[i], round, data );
		_syncingLoadout = false;

		if ( _loadoutSummary != null && _loadoutSummary.IsValid() )
		{
			double roundLength = data.PropLength + data.ProjLength + data.Tracer;
			_loadoutSummary.Text = data.MaxTotalLength > 0.0
				? string.Format( CultureInfo.InvariantCulture, "Round length {0:0.0} / {1:0.#} cm", roundLength, data.MaxTotalLength )
				: string.Format( CultureInfo.InvariantCulture, "Round length {0:0.0} cm", roundLength );
		}
		RefreshTracerToggle( data );

		RefreshCrateStats();
	}

	void AddTracerToggle( Panel parent )
	{
		_tracerToggle = AddClickable( parent, "loadout-toggle", ToggleTracer );
		if ( _tracerToggle == null ) return;
		_tracerToggleIcon = AddIcon( _tracerToggle, "loadout-toggle-box", "check_box_outline_blank" );
		_tracerToggleLabel = AddLabel( _tracerToggle, "loadout-toggle-label", "Enable tracer" );
		_tracerToggleNote = AddLabel( _tracerToggle, "loadout-toggle-note", "" );
	}

	void ToggleTracer()
	{
		if ( _tool == null ) return;
		_tool.TracerEnabled = !_tool.TracerEnabled;
		RefreshLoadout();
	}

	void RefreshTracerToggle( AceDamageRoundData data )
	{
		bool on = _tool != null && _tool.TracerEnabled;
		double tracerCm = data != null ? Math.Min( data.Caliber / 5.0, 3.0 ) : 0.0;
		if ( _tracerToggle != null && _tracerToggle.IsValid() ) _tracerToggle.SetClass( "checked", on );
		if ( _tracerToggleIcon != null && _tracerToggleIcon.IsValid() )
			_tracerToggleIcon.Text = on ? "check_box" : "check_box_outline_blank";
		if ( _tracerToggleLabel != null && _tracerToggleLabel.IsValid() )
			_tracerToggleLabel.Text = on ? "Tracer: " + tracerCm.ToString( "0.#", CultureInfo.InvariantCulture ) + " cm" : "Enable tracer";
		if ( _tracerToggleNote != null && _tracerToggleNote.IsValid() )
			_tracerToggleNote.Text = on ? "Bright flight trail" : "Traceless shell";
	}

	void FillLoadoutRow( AceLoadoutSliderRow row, string round, AceDamageRoundData data )
	{
		if ( row == null || row.Slider == null || data == null ) return;
		float min = 0f, max = 1f, value = 0f, step = row.Step;
		int decimals = row.Decimals;
		string info = "";

		switch ( row.Key )
		{
			case "prop":
			{
				min = (float)Math.Max( data.MinPropLength, 0.01 );
				max = (float)Math.Max( data.MaxPropLength, min + 0.1 );
				value = (float)data.PropLength;
				float range = max - min;
				step = range <= 0.8f ? 0.05f : 0.1f;
				decimals = step < 0.1f ? 2 : 1;
				max = Math.Max( max, min + step * 2f );
				info = "Propellant mass " + MassText( data.PropMass );
				break;
			}
			case "proj":
			{
				min = (float)Math.Max( data.MinProjLength, 0.01 );
				max = (float)Math.Max( data.MaxProjLength, min + 0.1 );
				value = (float)data.ProjLength;
				float range = max - min;
				step = range <= 0.8f ? 0.05f : 0.1f;
				decimals = step < 0.1f ? 2 : 1;
				max = Math.Max( max, min + step * 2f );
				info = "Projectile mass " + MassText( data.ProjMass );
				break;
			}
			case "filler":
			{
				bool cavity = round == AceDamageRoundTypes.HP;
				min = 0f;
				max = (float)Math.Max( cavity ? data.MaxCavVol : data.MaxFillerVol, 0.5 );
				value = (float)( cavity ? data.CavVol : data.FillerVol );
				step = max <= 3f ? 0.1f : 1f;
				decimals = step < 1f ? 1 : 0;
				info = cavity
					? "Expanded caliber " + ( data.ExpCaliber * 10.0 ).ToString( "0", CultureInfo.InvariantCulture ) + " mm"
					: "HE filler " + MassText( data.FillerMass );
				break;
			}
			case "subcal":
			{
				min = (float)data.MinCalMult;
				max = (float)Math.Max( data.MaxCalMult, min + 0.01 );
				value = (float)data.SCalMult;
				step = 0.01f;
				decimals = 2;
				info = "Dart caliber " + ( data.Caliber * data.SCalMult * 10.0 ).ToString( "0", CultureInfo.InvariantCulture ) + " mm";
				break;
			}
			case "detdelay":
			{
				min = 0f;
				max = 1f;
				value = (float)data.DetDelay;
				step = 0.01f;
				decimals = 2;
				info = "Delay " + Math.Round( data.DetDelay * 1000.0 ).ToString( "0", CultureInfo.InvariantCulture ) + " ms";
				break;
			}
			case "cone":
			case "cone2":
			{
				min = 0f;
				max = (float)Math.Max( data.MaxConeAng, 1.0 );
				value = (float)( row.Key == "cone2" ? data.ConeAng2 : data.ConeAng );
				step = 1f;
				decimals = 0;
				info = "Max " + max.ToString( "0", CultureInfo.InvariantCulture ) + "°";
				break;
			}
			case "healloc":
			{
				min = 0.05f;
				max = 0.95f;
				value = Math.Clamp( (float)data.HEAllocation, min, max );
				step = 0.01f;
				decimals = 0;
				info = "1st " + Math.Round( ( 1.0 - value ) * 100.0 ).ToString( "0", CultureInfo.InvariantCulture )
					+ "% · 2nd " + Math.Round( value * 100.0 ).ToString( "0", CultureInfo.InvariantCulture ) + "%";
				break;
			}
		}

		value = Math.Clamp( value, min, max );
		row.Min = min;
		row.Max = max;
		row.Step = step;
		row.Decimals = decimals;
		row.Slider.Min = min;
		row.Slider.Max = max;
		row.Slider.Step = step;
		row.Slider.Value = value;
		if ( row.Readout != null && row.Readout.IsValid() )
		{
			bool whole = row.Unit == "°";
			float editMin = min;
			float editMax = max;
			float editValue = value;
			string editFormat = "0.2###";
			if ( row.Unit == "alloc" )
			{
				// Display is "first/second %" (e.g. 75/25); typing edits the second share in %.
				editMin = min * 100f;
				editMax = max * 100f;
				editValue = value * 100f;
				editFormat = "0.##";
			}
			row.Readout.SetRange( editMin, editMax, whole, editFormat );
			row.Readout.SetValue( editValue, FormatLoadoutValue( value, row.Unit, decimals ) );
		}
		SetLabelText( row.Info, info );
	}

	static string FormatLoadoutValue( float value, string unit, int decimals )
	{
		switch ( unit )
		{
			case "cm":
				return value.ToString( decimals >= 2 ? "0.00" : "0.0", CultureInfo.InvariantCulture ) + " cm";
			case "cm³":
				return value.ToString( decimals >= 1 ? "0.0" : "0", CultureInfo.InvariantCulture ) + " cm³";
			case "×":
				return value.ToString( "0.00", CultureInfo.InvariantCulture ) + " ×";
			case "s":
				return value.ToString( "0.00", CultureInfo.InvariantCulture ) + " s";
			case "°":
				return value.ToString( "0", CultureInfo.InvariantCulture ) + "°";
			case "alloc":
				return Math.Round( ( 1f - value ) * 100f ).ToString( "0", CultureInfo.InvariantCulture ) + "/"
					+ Math.Round( value * 100f ).ToString( "0", CultureInfo.InvariantCulture );
			default:
				return value.ToString( "0.##", CultureInfo.InvariantCulture );
		}
	}

	static string MassText( double kg )
	{
		if ( kg >= 1.0 ) return kg.ToString( "0.##", CultureInfo.InvariantCulture ) + " kg";
		return Math.Round( kg * 1000.0 ).ToString( "0", CultureInfo.InvariantCulture ) + " g";
	}

	/// <summary>Peak flight speed (m/s) of the spec motor simulated on the pure flight
	/// model (kick + boost + motor, drag/gravity): the number players gauge
	/// propellant/motor choices against in Crate Config.</summary>
	static double MissileTopSpeedMps( AceMissileSpec spec )
	{
		if ( spec == null ) return 0.0;
		var state = new AceMissileFlightState();
		state.Init( 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, spec );
		double top = spec.LaunchKickMps;
		double limit = spec.BurnDelayS + spec.BurnTimeS + spec.BoostDelayS + spec.BoostTimeS + 2.0;
		const double dt = 1.0 / 60.0;
		for ( int i = 0; i < 60 * 240 && state.Time < limit; i++ )
		{
			state.Step( dt, spec );
			if ( state.SpeedMps > top ) top = state.SpeedMps;
		}
		return top;
	}

	void RefreshCrateStats()
	{
		if ( _tool == null ) return;

		AceCratePreview preview = AceInfo.PreviewCrateScalable(
			_tool.CrateLengthIn, _tool.CrateWidthIn, _tool.CrateHeightIn,
			_tool.CrateWeaponId, _tool.RoundType,
			_tool.CurrentLoadout().ToInput() );

		if ( preview == null || preview.Round == null || !preview.Round.Fireable )
		{
			SetLabelText( _crateCapacity, "—" );
			SetLabelText( _crateSpeed, "—" );
			SetLabelText( _cratePen, "—" );
			SetLabelText( _crateCost, "—" );
			if ( _crateMissileSpeedRow != null ) _crateMissileSpeedRow.SetClass( "hidden", true );
			string err = preview == null ? "unavailable" : ( !string.IsNullOrEmpty( preview.Error ) ? preview.Error : ( preview.Round != null ? preview.Round.Error : "unavailable" ) );
			SetCrateNote( "Crate unavailable: " + err );
			return;
		}

		AceMissileSpec missileSpec = CratesConfiguredMissile();
		bool missileAmmo = missileSpec != null;
		SetLabelText( _crateCapacity, preview.Capacity + " rds" );
		// Warhead velocity responds to the propellant slider (incl. HEAT slug MV
		// via the converted round); shown for missiles too, not just filler mass.
		SetLabelText( _crateSpeed, preview.Round.MuzzleVelMps.ToString( "0" ) + " m/s" );
		if ( _crateMissileSpeedRow != null )
		{
			_crateMissileSpeedRow.SetClass( "hidden", !missileAmmo );
			if ( missileAmmo ) SetLabelText( _crateMissileSpeed, MissileTopSpeedMps( missileSpec ).ToString( "0" ) + " m/s" );
		}
		string type = _tool.RoundType ?? "AP";
		bool theat = AceLoadoutRules.IsTheatRound( type );
		SetLabelText( _cratePenName, theat ? "Penetration (1st)" : ( type == AceDamageRoundTypes.HE ? "Max penetration (est.)" : "Max penetration" ) );
		SetLabelText( _cratePen, AceInfo.PenetrationText( preview.Round, type ) );
		_cratePen2Row.SetClass( "hidden", !theat );
		if ( theat ) SetLabelText( _cratePen2, preview.Round.MaxPen2Mm.ToString( "0.#" ) + " mm" );
		SetLabelText( _crateCost, preview.Round.BaseCost.ToString( "0.##" ) + " pts" );
		SetCrateNote( preview.Capacity > 0 ? "" : "Crate too small for this round — spawns with 0 rounds. Increase the dimensions below." );
	}

	/// <summary>
	/// Walks a coarse propellant x projectile grid and applies the combination with the
	/// highest converted penetration. Only offered for kinetic rounds (AP/APHE/APDS/
	/// APFSDS/HVAP/HP/FL); chemical rounds are driven by filler/cone values instead.
	/// </summary>
	void OptimizePenetration()
	{
		if ( _tool == null ) return;
		string round = _tool.RoundType ?? "AP";
		string weaponId = _tool.CrateWeaponId ?? "";
		AceDamageGunDefinition definition = AceInfo.DefinitionForWeapon( weaponId );
		if ( definition == null ) return;
		double maxTotal = definition.MaxLengthCm;
		if ( maxTotal <= 0.2 ) return;

		AceAmmoLoadout current = _tool.CurrentLoadout();
		double bestPen = -1.0;
		float bestProp = current.PropLengthCm;
		float bestProj = current.ProjLengthCm;
		const int steps = 32;
		for ( int i = 1; i < steps; i++ )
		{
			float prop = (float)( maxTotal * i / steps );
			for ( int j = 1; j < steps; j++ )
			{
				float proj = (float)( maxTotal * j / steps );
				if ( prop + proj > maxTotal + 0.0001 ) continue;
				AceAmmoLoadout trial = CopyLoadout( current );
				trial.PropLengthCm = prop;
				trial.ProjLengthCm = proj;
				AceDamageRoundData data = AceInfo.ConvertRound( weaponId, round, trial.ToInput() );
				if ( data == null ) continue;
				AceDamageRoundDisplayData display = AceDamageRoundConverter.GetDisplayData( data, round );
				double pen = display != null ? display.MaxPen : 0.0;
				if ( pen > bestPen )
				{
					bestPen = pen;
					bestProp = prop;
					bestProj = proj;
				}
			}
		}
		if ( bestPen < 0.0 ) return;

		_tool.PropLengthCm = bestProp;
		_tool.ProjLengthCm = bestProj;
		RefreshLoadout();
		AceLog.Info( $"AceArmory: max-pen loadout {round} prop={bestProp:0.##}cm proj={bestProj:0.##}cm pen={bestPen:0.#}mm" );
	}

	static AceAmmoLoadout CopyLoadout( AceAmmoLoadout src )
	{
		var dst = new AceAmmoLoadout();
		if ( src == null ) return dst;
		dst.PropLengthCm = src.PropLengthCm;
		dst.ProjLengthCm = src.ProjLengthCm;
		dst.FillerVolume = src.FillerVolume;
		dst.DetDelaySeconds = src.DetDelaySeconds;
		dst.ConeAngleDeg = src.ConeAngleDeg;
		dst.ConeAngle2Deg = src.ConeAngle2Deg;
		dst.HEAllocation = src.HEAllocation;
		dst.SubCaliberMult = src.SubCaliberMult;
		return dst;
	}

	void SetCrateNote( string text )
	{
		bool show = !string.IsNullOrEmpty( text );
		if ( _crateNoteBox != null && _crateNoteBox.IsValid() )
			_crateNoteBox.SetClass( "hidden", !show );
		if ( _crateNote == null || !_crateNote.IsValid() ) return;
		_crateNote.Text = text ?? "";
	}
}

/// <summary>One dynamic loadout slider row (slider + readout + info) owned by the Crate Config pane.</summary>
public sealed class AceLoadoutSliderRow
{
	public string Key = "";
	public string Unit = "";
	public float Step = 1f;
	public int Decimals;
	public float Min;
	public float Max;
	public SliderControl Slider;
	public AceInlineNumber Readout;
	public Label Info;
}

/// <summary>Scroll pane whose wheel notch is scaled down for the compact ACE tree.</summary>
public sealed class AceSlowScrollPanel : Panel
{
	public float WheelScale { get; set; } = 0.4f;

	public override void OnMouseWheel( Vector2 value )
	{
		if ( value == Vector2.Zero || WheelScale == 1f )
		{
			base.OnMouseWheel( value );
			return;
		}
		base.OnMouseWheel( value * Math.Max( WheelScale, 0.05f ) );
	}
}
