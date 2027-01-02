// ACE HUD overlay: a compact active-tool chip (bottom-left) plus a slim aim
// readout next to the crosshair whenever the local player looks at an AceGun,
// AceAmmoCrate, AceMissileRack, AceEngineComponent, AceGearboxComponent or
// AceFuelTankComponent, or — while the active toolgun mode is AceArmorTool — at
// an ACE armor prop (or a plain rigidbody preview). AceHudSystem
// attaches one AceHudPanel to the scene's "Hud" ScreenPanel at runtime; the panel
// updates from live component state. The overlay deliberately stays small:
// name/status, ammo + round (or armour), three core numbers and (for guns) the
// heat bar. It uses the stock S&box HUD palette (dark translucent neutral + blue
// accent, see ace_hud.scss).
using System;
using System.Collections.Generic;
using Sandbox.UI;

public sealed class AceHudSystem : GameObjectSystem
{
	AceHudPanel _panel;

	public AceHudSystem( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.StartUpdate, 300, EnsurePanel, "ACE HUD" );
	}

	void EnsurePanel()
	{
		if ( !Game.IsPlaying || Scene == null || !Scene.IsValid ) return;
		if ( _panel != null && _panel.IsValid() ) return;

		ScreenPanel hud = null;
		ScreenPanel fallback = null;
		foreach ( ScreenPanel screen in Scene.GetAllComponents<ScreenPanel>() )
		{
			if ( screen == null || !screen.IsValid() ) continue;
			if ( fallback == null ) fallback = screen;
			if ( screen.GameObject != null && screen.GameObject.Name == "Hud" )
			{
				hud = screen;
				break;
			}
		}
		if ( hud == null ) hud = fallback;
		if ( hud == null ) return;
		Panel root = hud.GetPanel();
		if ( root == null ) return;

		foreach ( Panel child in root.Children )
		{
			if ( child is AceHudPanel existing && existing.IsValid() )
			{
				_panel = existing;
				_panel.Bind( Scene );
				return;
			}
		}
		_panel = root.AddChild<AceHudPanel>();
		if ( _panel != null ) _panel.Bind( Scene );
	}
}

public sealed class AceHudPanel : Panel
{
	Scene _scene;
	float _since;

	Panel _strip;
	IconPanel _stripIcon;
	Label _stripBrand;
	Label _stripTitle;

	Panel _aim;
	Panel _ammoRow;
	Label _aimTitle;
	Label _aimBadge;
	Label _aimSub;
	Label _ammoValue;
	Label _ammoUnit;
	Label _ammoNote;
	Label[] _statLabels = new Label[3];
	Label[] _statValues = new Label[3];
	Panel[] _statCells = new Panel[3];
	Panel _stats;
	Panel _tempRow;
	Label _tempLabel;
	Label _tempValue;
	Panel _tempFill;

	string _lastAimSig = "";
	string _stripSig = "";
	bool _built;

	// Hover dwell + fade-in: the aim card only appears after the crosshair has
	// rested on the same gun/crate/rack for 200ms, then CSS fades/slides it in.
	const double AimHoverDelaySeconds = 0.2;
	// ACE Armor Properties hover is a quick inspect card: the armor/plain card
	// appears after 50ms on the same target (the armor tool never shows gun/crate
	// hover cards). Changing target, kind or tool mode restarts this dwell.
	const double ArmorAimHoverDelaySeconds = 0.05;
	GameObject _hoverTarget;
	string _hoverKind = "";
	double _hoverStart;
	bool _aimVisible;

	public void Bind( Scene scene )
	{
		_scene = scene;
		if ( _built ) return;
		_built = true;
		StyleSheet.Load( "/ace/ui/ace_hud.scss" );
		AddClass( "ace-hud" );
		BuildStrip();
		BuildAim();
		SetClass( "hidden", true );
	}

	void BuildStrip()
	{
		_strip = AddChild<Panel>( "hud-tool-strip" );
		_strip.SetClass( "hidden", true );
		_stripIcon = _strip.AddChild<IconPanel>( "strip-icon" );
		_stripBrand = _strip.AddChild<Label>( "strip-brand" );
		_stripTitle = _strip.AddChild<Label>( "strip-title" );
	}

	void BuildAim()
	{
		_aim = AddChild<Panel>( "hud-aim" );

		Panel head = _aim.AddChild<Panel>( "aim-head" );
		Panel titleRow = head.AddChild<Panel>( "aim-title-row" );
		_aimTitle = titleRow.AddChild<Label>( "aim-title" );
		_aimBadge = titleRow.AddChild<Label>( "aim-badge" );
		_aimSub = head.AddChild<Label>( "aim-sub" );

		_ammoRow = _aim.AddChild<Panel>( "aim-ammo-row" );
		_ammoValue = _ammoRow.AddChild<Label>( "aim-ammo-value" );
		_ammoUnit = _ammoRow.AddChild<Label>( "aim-ammo-unit" );
		_ammoNote = _ammoRow.AddChild<Label>( "aim-ammo-note" );

		_stats = _aim.AddChild<Panel>( "aim-stats" );
		for ( int i = 0; i < 3; i++ )
		{
			Panel cell = _stats.AddChild<Panel>( "aim-stat" );
			_statCells[i] = cell;
			_statLabels[i] = cell.AddChild<Label>( "aim-stat-label" );
			_statValues[i] = cell.AddChild<Label>( "aim-stat-value" );
		}

		_tempRow = _aim.AddChild<Panel>( "aim-temp" );
		Panel tempTop = _tempRow.AddChild<Panel>( "aim-temp-top" );
		_tempLabel = tempTop.AddChild<Label>( "aim-temp-label" );
		_tempLabel.Text = "Heat";
		_tempValue = tempTop.AddChild<Label>( "aim-temp-value" );
		Panel meter = _tempRow.AddChild<Panel>( "aim-meter" );
		_tempFill = meter.AddChild<Panel>( "aim-meter-fill" );
	}

	public override void Tick()
	{
		base.Tick();
		if ( !Game.IsPlaying || _scene == null || !_scene.IsValid || !_built )
		{
			SetClass( "hidden", true );
			SetAimVisible( false );
			return;
		}

		_since += Time.Delta;
		if ( _since < 0.05f ) return;
		_since = 0f;

		Player player = Player.FindLocalPlayer();
		if ( player == null || !player.IsValid() )
		{
			_strip.SetClass( "hidden", true );
			SetAimVisible( false );
			_hoverTarget = null;
			_hoverKind = "";
			_stripSig = "";
			_lastAimSig = "";
			return;
		}

		UpdateToolStrip( player );
		UpdateAim( player );
		UpdateWireHud( player );
	}

	void UpdateToolStrip( Player player )
	{
		// Only the tool mode on the weapon actually in hand earns the ACE strip:
		// every Toolgun carries all tool modes (disabled), so FindLocalToolMode
		// reports ACE Menu even while the player holds the physgun/crowbar.
		Toolgun toolgun = player.GetComponent<PlayerInventory>()?.ActiveWeapon as Toolgun;
		ToolMode mode = toolgun != null ? toolgun.GetCurrentMode() : null;
		AceCombatTool combat = mode as AceCombatTool;
		AceArmorTool armor = mode as AceArmorTool;
		if ( combat == null && armor == null )
		{
			if ( _stripSig != "none" )
			{
				_stripSig = "none";
				_strip.SetClass( "hidden", true );
			}
			return;
		}

		string icon = "gps_fixed";
		string brand = "ACE Menu";
		string title = "";
		if ( combat != null )
		{
			string linkLabel = combat.LinkSelectionLabel;
			if ( !string.IsNullOrEmpty( linkLabel ) )
			{
				icon = "link";
				brand = "ACE Link";
				title = linkLabel + " → aim at target + RMB (hold E to unlink)";
			}
			else if ( combat.SpawnKind == 2 )
			{
				icon = "inventory_2";
				title = "Crate Config · " + ( combat.RoundType ?? "AP" ) + " · " + ( combat.CrateWeaponId ?? "100mmC" );
			}
			else if ( combat.SpawnKind == 3 )
			{
				icon = "rocket_launch";
				AceMissileSpec spec = AceMissileDatabase.Find( combat.MissileId );
				AceRackDef rack = spec != null ? AceRackDatabase.Find( spec.DefaultRack ) : null;
				title = ( spec != null ? spec.Name : ( combat.MissileId ?? "Missile" ) ) + " · " + ( rack != null ? rack.Name : "rack" );
			}
			else
			{
				AceGunData data = AceGunDatabase.Get( combat.GunId );
				title = data != null ? data.Name : ( combat.GunId ?? "Gun" );
			}
		}
		else if ( armor != null )
		{
			icon = "shield";
			brand = "ACE Armor";
			AceArmorMaterial mat = AceArmorMaterialDatabase.Find( armor.MaterialId );
			string duct = ( armor.Ductility >= 0f ? "+" : "" ) + MathF.Round( armor.Ductility ).ToString( "0" ) + "%";
			title = ( mat != null ? mat.Sname : armor.MaterialId ) + " · " + armor.ThicknessMm.ToString( "0.#" ) + " mm · " + duct;
		}

		string sig = icon + "|" + brand + "|" + title;
		if ( sig == _stripSig )
		{
			_strip.SetClass( "hidden", false );
			return;
		}
		_stripSig = sig;
		_stripIcon.Text = icon;
		_stripBrand.Text = brand;
		_stripTitle.Text = title;
		_strip.SetClass( "hidden", false );
	}

	// Wirebox creates a global "wire_hud" ScreenPanel that shows device port tips
	// whenever any player aims at a wire node (its own OnUpdate ensures it). That
	// constant overlay is noise during normal ACE play, so keep it hidden unless
	// the player actually has a Wirebox tool selected. Detection is by type name
	// only: no Wirebox types are referenced, so ACE still runs without the addon.
	void UpdateWireHud( Player player )
	{
		bool showWireHud = false;
		Toolgun toolgun = player.GetComponent<PlayerInventory>()?.ActiveWeapon as Toolgun;
		ToolMode mode = toolgun != null ? toolgun.GetCurrentMode() : null;
		// Keep the Wirebox tip overlay for Wirebox tools (and other non-ACE tools);
		// hide it for ACE Menu / ACE Armor Properties and whenever a non-toolgun is
		// held. (Breen scripts cannot call GetType() on script ToolModes.)
		showWireHud = mode != null && !( mode is AceCombatTool ) && !( mode is AceArmorTool );

		foreach ( ScreenPanel screen in _scene.GetAllComponents<ScreenPanel>() )
		{
			if ( screen == null || screen.GameObject == null || screen.GameObject.Name != "wire_hud" ) continue;
			Panel panel = screen.GetPanel();
			if ( panel == null ) continue;
			DisplayMode desired = showWireHud ? DisplayMode.Flex : DisplayMode.None;
			if ( panel.Style.Display != desired ) panel.Style.Display = desired;
		}
	}

	void SetAimVisible( bool visible )
	{
		if ( _aim == null || !_aim.IsValid() ) return;
		if ( _aimVisible == visible ) return;
		_aimVisible = visible;
		_aim.SetClass( "visible", visible );
		if ( !visible ) _lastAimSig = "";
	}

	void UpdateAim( Player player )
	{
		// Camera views (placed camera entities / photo mode, used for recording):
		// hide the aim card entirely. The normal play camera is a bridge camera
		// driven by the player (not parented under the pawn), so parentage is not
		// a usable signal; CameraViewSystem.ActiveCamera and PhotoModeSystem are.
		bool cameraView = false;
		try
		{
			CameraViewSystem cvs = _scene != null ? CameraViewSystem.Get( _scene ) : null;
			if ( cvs != null && cvs.ActiveCamera != null && cvs.ActiveCamera.IsValid() ) cameraView = true;
			if ( !cameraView && _scene != null )
			{
				PhotoModeSystem pms = _scene.Get<PhotoModeSystem>();
				if ( pms != null && pms.IsActive ) cameraView = true;
			}
		}
		catch { }
		if ( cameraView )
		{
			_hoverTarget = null;
			_hoverKind = "";
			SetAimVisible( false );
			_lastAimSig = "";
			return;
		}

		Ray ray = player.EyeTransform.ForwardRay;
		// Aim card range: ~10 m. Hover inspection is a close-range readout, not a
		// map-wide target marker (was 6000in, visible from across the map).
		SceneTraceResult trace = _scene.Trace.Ray( ray, 400f ).UseHitPosition( true ).IgnoreGameObjectHierarchy( player.GameObject ).Run();

		// ACE Armor Properties owns the aim card while its toolgun mode is active:
		// show armor/plain-prop inspection instead of the gun/crate/rack readout.
		GameObject hit = trace.Hit && trace.GameObject != null && trace.GameObject.IsValid() ? trace.GameObject : null;
		Toolgun toolgun = player.GetComponent<PlayerInventory>()?.ActiveWeapon as Toolgun;
		ToolMode activeMode = toolgun != null ? toolgun.GetCurrentMode() : null;
		AceArmorTool armorTool = activeMode as AceArmorTool;
		if ( armorTool != null )
		{
			UpdateArmorAim( hit, armorTool );
			return;
		}

		AceGun gun = null;
		AceAmmoCrate crate = null;
		AceMissileRack rack = null;
		AceEngineComponent engine = null;
		AceGearboxComponent gearbox = null;
		AceFuelTankComponent fuelTank = null;
		if ( trace.Hit && trace.GameObject != null && trace.GameObject.IsValid() )
		{
			gun = trace.GameObject.GetComponentInParent<AceGun>( true );
			if ( gun == null || !gun.IsValid() ) gun = null;
			if ( gun == null )
			{
				crate = trace.GameObject.GetComponentInParent<AceAmmoCrate>( true );
				if ( crate == null || !crate.IsValid() ) crate = null;
			}
			if ( gun == null && crate == null )
			{
				rack = trace.GameObject.GetComponentInParent<AceMissileRack>( true );
				if ( rack == null || !rack.IsValid() ) rack = null;
			}
			if ( gun == null && crate == null && rack == null )
			{
				engine = trace.GameObject.GetComponentInParent<AceEngineComponent>( true );
				if ( engine == null || !engine.IsValid() ) engine = null;
			}
			if ( gun == null && crate == null && rack == null && engine == null )
			{
				gearbox = trace.GameObject.GetComponentInParent<AceGearboxComponent>( true );
				if ( gearbox == null || !gearbox.IsValid() ) gearbox = null;
			}
			if ( gun == null && crate == null && rack == null && engine == null && gearbox == null )
			{
				fuelTank = trace.GameObject.GetComponentInParent<AceFuelTankComponent>( true );
				if ( fuelTank == null || !fuelTank.IsValid() ) fuelTank = null;
			}
		}

		if ( gun == null && crate == null && rack == null && engine == null && gearbox == null && fuelTank == null )
		{
			_hoverTarget = null;
			_hoverKind = "";
			SetAimVisible( false );
			_lastAimSig = "";
			return;
		}

		GameObject target = gun != null ? gun.GameObject
			: ( crate != null ? crate.GameObject
			: ( rack != null ? rack.GameObject
			: ( engine != null ? engine.GameObject
			: ( gearbox != null ? gearbox.GameObject : fuelTank.GameObject ) ) ) );
		string kind = gun != null ? "gun"
			: ( crate != null ? "crate"
			: ( rack != null ? "rack"
			: ( engine != null ? "engine"
			: ( gearbox != null ? "gearbox" : "tank" ) ) ) );
		if ( _hoverTarget != target || _hoverKind != kind )
		{
			// New target: restart the dwell timer and hide any previous card.
			_hoverTarget = target;
			_hoverKind = kind;
			_hoverStart = Time.NowDouble;
			_lastAimSig = "";
			SetAimVisible( false );
			return;
		}
		if ( Time.NowDouble - _hoverStart < AimHoverDelaySeconds ) return;

		bool combatCard = gun != null || crate != null || rack != null;
		string sig = combatCard ? BuildSignature( gun, crate, rack, player ) : BuildMobilitySignature( engine, gearbox, fuelTank, target );
		if ( sig != _lastAimSig )
		{
			_lastAimSig = sig;
			if ( combatCard ) RenderAim( gun, crate, rack, player );
			else RenderMobilityAim( engine, gearbox, fuelTank );
		}
		SetAimVisible( true );
	}

	// ACE Armor Properties aim card. The armor tool resolves AceArmor on the aimed
	// prop first; a plain Rigidbody shows the passive RHA armor it would activate
	// with on first contact (weight-derived, ACE_Check parity), not a tool preview.
	// Dwell is
	// short (ArmorAimHoverDelaySeconds); "armor"/"plain" kinds are disjoint from
	// the gun/crate/rack kinds, so switching tools always restarts the dwell.
	void UpdateArmorAim( GameObject hit, AceArmorTool armorTool )
	{
		AceArmor armor = null;
		Rigidbody body = null;
		if ( hit != null && hit.IsValid() )
		{
			armor = hit.GetComponentInParent<AceArmor>( true );
			if ( armor != null && ( !armor.IsValid() || armor.GameObject == null || !armor.GameObject.IsValid() ) ) armor = null;
			if ( armor == null )
			{
				body = hit.GetComponentInParent<Rigidbody>( true );
				if ( body != null && ( !body.IsValid() || body.GameObject == null || !body.GameObject.IsValid() ) ) body = null;
			}
		}

		if ( armor == null && body == null )
		{
			_hoverTarget = null;
			_hoverKind = "";
			SetAimVisible( false );
			_lastAimSig = "";
			return;
		}

		GameObject target = armor != null ? armor.GameObject : body.GameObject;
		string kind = armor != null ? "armor" : "plain";
		if ( _hoverTarget != target || _hoverKind != kind )
		{
			// New target/kind (or returning from another tool): restart the dwell and
			// hide any previous card.
			_hoverTarget = target;
			_hoverKind = kind;
			_hoverStart = Time.NowDouble;
			_lastAimSig = "";
			SetAimVisible( false );
			return;
		}
		if ( Time.NowDouble - _hoverStart < ArmorAimHoverDelaySeconds ) return;

		string targetName = TargetName( target, hit, armor != null ? "ACE Armor" : "Plain Prop" );
		string sig = armor != null
			? BuildArmorSignature( armor, targetName )
			: BuildPlainSignature( body, targetName );
		if ( sig != _lastAimSig )
		{
			_lastAimSig = sig;
			if ( armor != null ) RenderArmor( armor, targetName );
			else RenderPlain( body, targetName );
			FitAmmoValue();
		}
		SetAimVisible( true );
	}

	string BuildSignature( AceGun gun, AceAmmoCrate crate, AceMissileRack rack, Player player )
	{
		if ( gun != null )
		{
			AceRoundPreview preview = AceInfo.PreviewForGun( gun );
			return "gun|" + gun.GunId + "|" + gun.RoundType + "|" + gun.AmmoCount + "|" + gun.MaxAmmo + "|" + gun.IsReloading + "|"
				+ (int)MathF.Round( Math.Max( gun.ReloadRemainingSeconds, 0f ) * 10f ) + "|" + ( gun.FuseMode ?? "" ) + "|" + gun.FuseTimeSeconds + "|"
				+ (int)MathF.Round( Math.Max( gun.TemperatureC, 20f ) ) + "|" + gun.HeatEnabled + "|" + gun.MaxHeatC + "|" + gun.LongBarrel + "|"
				+ AceInfo.LinkedStoreAmmo( gun ) + "|" + AceInfo.GunUsesMagazine( gun ) + "|" + gun.MagReloadSeconds + "|" + gun.ReloadSeconds + "|"
				+ ( preview != null ? preview.Fireable + "|" + (int)( preview.MaxPenMm * 10 ) + "|" + (int)( preview.MaxPen2Mm * 10 ) + "|" + (int)( preview.FirepowerPoints * 10 ) + "|" + (int)( preview.ConfiguredRps * 100 ) : "" );
		}
		if ( crate != null )
		{
			return "crate|" + crate.CrateId + "|" + crate.GunId + "|" + crate.RoundType + "|" + crate.AmmoCount + "|" + crate.Capacity
				+ "|" + crate.EffectiveLengthIn + "|" + crate.EffectiveWidthIn + "|" + crate.EffectiveHeightIn
				+ "|" + crate.PropLengthCm + "|" + crate.ProjLengthCm + "|" + crate.FillerVolume
				+ "|" + crate.DetDelaySeconds + "|" + crate.ConeAngleDeg + "|" + crate.ConeAngle2Deg + "|" + crate.HEAllocation + "|" + crate.SubCaliberMult
				+ "|" + crate.GuidanceName + "|" + crate.FuseName + "|" + crate.SupplyActive;
		}
		if ( rack != null )
		{
			return "rack|" + rack.MissileId + "|" + rack.RackId + "|" + rack.WarheadRoundType + "|" + rack.LoadedCount + "|" + rack.Capacity
				+ "|" + rack.FuseMode + "|" + rack.IsReloading + "|" + (int)MathF.Round( (float)rack.ReloadRemainingSeconds * 10f )
				+ "|" + ( rack.HasAnyLinkedStore() ? "linked" : "unlinked" );
		}
		return "none";
	}

	string BuildArmorSignature( AceArmor armor, string targetName )
	{
		// Include every value the card renders (plus target identity/name) so the
		// card updates live when armour settings, health or the target change.
		return "armor|" + armor.EntityId.ToString() + "|" + targetName + "|" + ( armor.MaterialId ?? "" ) + "|" + armor.Ductility + "|"
			+ armor.Health + "|" + armor.MaxHealth + "|" + armor.ArmourMm + "|" + armor.MaxArmourMm + "|" + armor.IsDestroyed;
	}

	string BuildPlainSignature( Rigidbody body, string targetName )
	{
		double armourMm = 0.0;
		double health = 0.0;
		bool ok = AceArmorActions.TryDerivePassiveArmor( body.GameObject, out armourMm, out health );
		return "plain|" + body.GameObject.Id.ToString() + "|" + targetName + "|" + ok + "|" + (int)MathF.Round( (float)armourMm * 10f ) + "|" + (int)MathF.Round( (float)health * 10f );
	}

	static string LinkSummary( List<GameObject> links )
	{
		int count = 0;
		if ( links != null )
		{
			for ( int i = 0; i < links.Count; i++ )
			{
				GameObject go = links[i];
				if ( go != null && go.IsValid() ) count++;
			}
		}
		return count.ToString();
	}

	static AceInternalComponent InternalOf( GameObject go )
	{
		return go != null && go.IsValid() ? go.GetComponent<AceInternalComponent>() : null;
	}

	static double HealthPercent( AceInternalComponent internalComp )
	{
		if ( internalComp == null || !internalComp.IsValid() || internalComp.MaxHealth <= 0f ) return -1.0;
		return Math.Clamp( internalComp.Health / internalComp.MaxHealth * 100.0, 0.0, 100.0 );
	}

	static bool InternalDestroyed( AceInternalComponent internalComp )
	{
		return internalComp != null && internalComp.IsValid() && internalComp.IsDestroyed;
	}

	static string InternalSignature( AceInternalComponent internalComp )
	{
		if ( internalComp == null || !internalComp.IsValid() ) return "nointernal";
		return (int)Math.Round( internalComp.Health * 10.0 ) + "/" + (int)Math.Round( internalComp.MaxHealth * 10.0 ) + "/" + internalComp.IsDestroyed;
	}

	string BuildMobilitySignature( AceEngineComponent engine, AceGearboxComponent gearbox, AceFuelTankComponent tank, GameObject target )
	{
		string targetKey = target != null && target.IsValid() ? target.Id.ToString() + "|" + target.Name : "";
		if ( engine != null )
		{
			AceInternalComponent internalComp = InternalOf( engine.GameObject );
			return "engine|" + targetKey + "|" + engine.EngineId + "|" + engine.Running + "|" + engine.Active + "|" + engine.HasFuel
				+ "|" + (int)Math.Round( engine.FlywheelRpm ) + "|" + (int)Math.Round( engine.TorqueNm * 10.0 ) + "|" + (int)Math.Round( engine.PowerKw * 10.0 )
				+ "|" + (int)Math.Round( engine.FuelUseLpm * 100.0 ) + "|" + (int)Math.Round( engine.EngineHeatC ) + "|" + (int)Math.Round( engine.Throttle * 100f )
				+ "|" + LinkSummary( engine.FuelLinks ) + "|" + LinkSummary( engine.GearLinks ) + "|" + InternalSignature( internalComp );
		}
		if ( gearbox != null )
		{
			AceInternalComponent internalComp = InternalOf( gearbox.GameObject );
			return "gearbox|" + targetKey + "|" + gearbox.GearboxId + "|" + gearbox.Gear + "|" + gearbox.Drive + "|" + gearbox.InGear
				+ "|" + (int)Math.Round( gearbox.GearRatio * 100.0 ) + "|" + (int)Math.Round( gearbox.RequestedTorque * 10.0 ) + "|" + (int)Math.Round( gearbox.InputRpm )
				+ "|" + gearbox.IsAutomatic + "|" + gearbox.IsCvt + "|" + LinkSummary( gearbox.EngineLinks ) + "|" + LinkSummary( gearbox.WheelLinks ) + "|" + InternalSignature( internalComp );
		}
		if ( tank != null )
		{
			AceInternalComponent internalComp = InternalOf( tank.GameObject );
			return "tank|" + targetKey + "|" + tank.FuelType + "|" + tank.Shape + "|" + (int)Math.Round( tank.LengthIn * 10f ) + "|" + (int)Math.Round( tank.WidthIn * 10f ) + "|" + (int)Math.Round( tank.HeightIn * 10f )
				+ "|" + (int)Math.Round( tank.FuelL * 10f ) + "|" + (int)Math.Round( tank.CapacityL * 10f ) + "|" + LinkSummary( tank.EngineLinks ) + "|" + InternalSignature( internalComp );
		}
		return "mobility|none";
	}

	/// <summary>ACE Menu mobility aim cards: engine, gearbox and fuel tank live state.</summary>
	void RenderMobilityAim( AceEngineComponent engine, AceGearboxComponent gearbox, AceFuelTankComponent tank )
	{
		ClearFuelPillStyle();
		_stats.SetClass( "hidden", false );
		_tempRow.SetClass( "hidden", true );
		_ammoNote.SetClass( "hidden", true );
		_tempFill.SetClass( "hot", false );
		_tempFill.SetClass( "danger", false );
		_tempLabel.Text = "Heat";
		if ( engine != null ) RenderEngine( engine );
		else if ( gearbox != null ) RenderGearbox( gearbox );
		else if ( tank != null ) RenderTank( tank );
		FitAmmoValue();
	}

	void RenderEngine( AceEngineComponent engine )
	{
		AceEngineSpec spec = engine.Spec ?? AceEngineDatabase.Find( engine.EngineId );
		AceInternalComponent internalComp = InternalOf( engine.GameObject );
		bool destroyed = InternalDestroyed( internalComp );
		string badge = "OFF";
		bool warn = false;
		bool danger = false;
		if ( destroyed ) { badge = "DESTROYED"; danger = true; }
		else if ( engine.Running ) badge = "RUNNING";
		else if ( engine.Active )
		{
			badge = engine.HasFuel ? "STALLED" : "NO FUEL";
			warn = true;
		}
		SetBadge( badge, warn, danger );

		_aimTitle.Text = spec != null && !string.IsNullOrEmpty( spec.Name ) ? spec.Name : engine.EngineId;
		string fuelType = spec != null && !string.IsNullOrEmpty( spec.FuelType ) ? spec.FuelType : "";
		double hp = HealthPercent( internalComp );
		string sub = "heat " + Math.Max( engine.EngineHeatC, 0.0 ).ToString( "0" ) + " °C";
		if ( hp >= 0.0 ) sub += " · hp " + hp.ToString( "0" ) + "%";
		sub += " · " + LinkSummary( engine.FuelLinks ) + " tank · " + LinkSummary( engine.GearLinks ) + " gearbox";
		_aimSub.Text = sub;

		_ammoValue.Text = Math.Max( engine.FlywheelRpm, 0.0 ).ToString( "0" );
		_ammoUnit.Text = "RPM";
		SetFuelPill( fuelType );
		SetStat( 0, "Torque", Math.Max( engine.TorqueNm, 0.0 ).ToString( "0.#" ) + " Nm" );
		SetStat( 1, "Power", Math.Max( engine.PowerKw, 0.0 ).ToString( "0.#" ) + " kW" );
		SetStat( 2, "Fuel use", Math.Max( engine.FuelUseLpm, 0.0 ).ToString( "0.##" ) + " L/min" );

		_tempRow.SetClass( "hidden", false );
		_tempLabel.Text = "Throttle";
		float throttle = Math.Clamp( engine.Throttle, 0f, 1f );
		_tempValue.Text = ( throttle * 100f ).ToString( "0" ) + "%";
		_tempFill.Style.Width = Length.Percent( Math.Max( throttle * 100f, 1f ) );
	}

	void RenderGearbox( AceGearboxComponent gearbox )
	{
		AceGearboxSpec spec = gearbox.Spec ?? AceGearboxDatabase.Find( gearbox.GearboxId );
		AceInternalComponent internalComp = InternalOf( gearbox.GameObject );
		bool destroyed = InternalDestroyed( internalComp );
		bool neutral = !gearbox.InGear || gearbox.Gear <= 0 || ( gearbox.IsAutomatic && gearbox.Drive <= 0 );
		bool reverse = !neutral && ( gearbox.GearRatio < 0.0 || ( gearbox.IsAutomatic && gearbox.Drive == 2 ) );
		string gearLabel = neutral ? "Neutral" : ( reverse ? "Reverse" : "Gear " + gearbox.Gear );

		if ( destroyed ) SetBadge( "DESTROYED", false, true );
		else if ( neutral ) SetBadge( "NEUTRAL", false, false );
		else if ( reverse ) SetBadge( "REVERSE", true, false );
		else SetBadge( "GEAR " + gearbox.Gear, false, false );

		_aimTitle.Text = spec != null && !string.IsNullOrEmpty( spec.Name ) ? spec.Name : gearbox.GearboxId;
		string mode = gearbox.IsCvt ? "CVT" : ( gearbox.IsAutomatic ? "Automatic" : "Manual" );
		double hp = HealthPercent( internalComp );
		string sub = mode + " · " + LinkSummary( gearbox.EngineLinks ) + " engine · " + LinkSummary( gearbox.WheelLinks ) + " output";
		if ( hp >= 0.0 ) sub += " · hp " + hp.ToString( "0" ) + "%";
		_aimSub.Text = sub;

		_ammoValue.Text = Math.Max( gearbox.InputRpm, 0.0 ).ToString( "0" );
		_ammoUnit.Text = "input RPM";
		SetStat( 0, "Gear", gearLabel );
		SetStat( 1, "Ratio", gearbox.GearRatio.ToString( "0.00" ) );
		SetStat( 2, "Torque", Math.Max( gearbox.RequestedTorque, 0.0 ).ToString( "0.#" ) + " Nm" );
	}

	void RenderTank( AceFuelTankComponent tank )
	{
		AceInternalComponent internalComp = InternalOf( tank.GameObject );
		bool destroyed = InternalDestroyed( internalComp );
		double fuel = Math.Max( tank.FuelL, 0.0 );
		double capacity = Math.Max( tank.CapacityL, 0.0 );
		double frac = capacity > 0.0 ? Math.Clamp( fuel / capacity, 0.0, 1.0 ) : 0.0;
		string unit = tank.FuelType == "Electric" ? "kWh" : "L";

		string badge;
		bool warn = false;
		bool danger = false;
		if ( destroyed ) { badge = "DESTROYED"; danger = true; }
		else if ( capacity <= 0.0 || fuel <= 0.0 ) { badge = "EMPTY"; danger = true; }
		else if ( frac < 0.15 ) { badge = "LOW"; warn = true; }
		else if ( frac >= 0.999 ) badge = "FULL";
		else badge = ( frac * 100.0 ).ToString( "0" ) + "%";
		SetBadge( badge, warn, danger );

		_aimTitle.Text = tank.FuelType == "Electric" ? "Li-Ion Battery" : tank.FuelType + " Fuel Tank";
		string dims = tank.LengthIn.ToString( "0.#" ) + " × " + tank.WidthIn.ToString( "0.#" ) + " × " + tank.HeightIn.ToString( "0.#" ) + " in";
		double hp = HealthPercent( internalComp );
		_aimSub.Text = dims + " · " + LinkSummary( tank.EngineLinks ) + " engine";

		_ammoValue.Text = fuel.ToString( "0.#" ) + " / " + capacity.ToString( "0.#" );
		_ammoUnit.Text = unit;
		SetStat( 0, "Fuel type", tank.FuelType );
		SetStat( 1, "Capacity", capacity.ToString( "0.#" ) + " " + unit );
		SetStat( 2, "Health", hp >= 0.0 ? hp.ToString( "0" ) + "%" : "—" );

		_tempRow.SetClass( "hidden", false );
		_tempLabel.Text = "Fuel";
		_tempValue.Text = ( frac * 100.0 ).ToString( "0" ) + "%";
		_tempFill.Style.Width = Length.Percent( Math.Max( (float)( frac * 100.0 ), 1f ) );
		_tempFill.SetClass( "hot", frac < 0.25 && frac > 0.0 );
		_tempFill.SetClass( "danger", frac <= 0.0 || destroyed );
	}

	void SetBadge( string text, bool warn, bool danger )
	{
		_aimBadge.Text = text;
		_aimBadge.SetClass( "warn", warn );
		_aimBadge.SetClass( "danger", danger );
	}

	/// <summary>Engine fuel-type pill; the fuel class selects its colour in ace_hud.scss.</summary>
	void SetFuelPill( string fuelType )
	{
		_ammoNote.SetClass( "fuel-petrol", fuelType == "Petrol" );
		_ammoNote.SetClass( "fuel-diesel", fuelType == "Diesel" );
		_ammoNote.SetClass( "fuel-electric", fuelType == "Electric" );
		_ammoNote.SetClass( "fuel-multifuel", fuelType == "Multifuel" );
		if ( string.IsNullOrEmpty( fuelType ) )
		{
			_ammoNote.SetClass( "hidden", true );
			return;
		}
		_ammoNote.Text = fuelType;
		_ammoNote.SetClass( "hidden", false );
	}

	void ClearFuelPillStyle()
	{
		_ammoNote.SetClass( "fuel-petrol", false );
		_ammoNote.SetClass( "fuel-diesel", false );
		_ammoNote.SetClass( "fuel-electric", false );
		_ammoNote.SetClass( "fuel-multifuel", false );
	}

	void SetStat( int index, string label, string value )
	{
		if ( index < 0 || index >= 3 ) return;
		_statCells[index].SetClass( "hidden", false );
		_statLabels[index].Text = label;
		_statValues[index].Text = value;
	}

	void RenderAim( AceGun gun, AceAmmoCrate crate, AceMissileRack rack, Player player )
	{
		ClearFuelPillStyle();
		_stats.SetClass( "hidden", false );
		_tempRow.SetClass( "hidden", true );
		if ( gun != null ) RenderGun( gun );
		else if ( crate != null ) RenderCrate( crate );
		else if ( rack != null ) RenderRack( rack );
		FitAmmoValue();
	}

	/// <summary>Step down the ammo font for long counts so big numbers stay inside the 232px card and the unit/pill never wrap.</summary>
	void FitAmmoValue()
	{
		int len = _ammoValue.Text != null ? _ammoValue.Text.Length : 0;
		_ammoValue.SetClass( "compact", len >= 11 && len < 14 );
		_ammoValue.SetClass( "condensed", len >= 14 && len < 17 );
		_ammoValue.SetClass( "tiny", len >= 17 );
	}

	void RenderGun( AceGun gun )
	{
		AceGunData data = AceGunDatabase.Get( gun.GunId );
		AceGunClassData cls = data != null ? data.GetClass() : null;
		AceRoundPreview preview = AceInfo.PreviewForGun( gun );
		string status = AceInfo.GunStatus( gun );
		bool warn = status == "RELOADING" || status == "HOT" || status.StartsWith( "RELOADING" );
		bool danger = status == "OVERHEATED" || status == "EMPTY";
		SetBadge( status, warn && !danger, danger );

		_aimTitle.Text = AceInfo.GunTitle( gun );
		bool linked = gun.ResolveLinkedStore() != null;
		_aimSub.Text = gun.GunId + " · " + ( cls != null ? cls.Id : "?" ) + ( gun.LongBarrel ? " · long barrel" : "" ) + ( linked ? " · linked" : " · unlinked" );

		// Magazine guns: left = rounds in the magazine, right = linked crate stock
		// (0 when no crate is linked). Direct-feed guns (no ACE magsize) show one
		// total number, left-aligned with the same "rounds" unit as crate cards.
		bool magazine = AceInfo.GunUsesMagazine( gun );
		if ( magazine )
			_ammoValue.Text = Math.Max( gun.AmmoCount, 0 ) + " / " + AceInfo.LinkedStoreAmmo( gun );
		else
			_ammoValue.Text = Math.Max( AceInfo.TotalAvailableAmmo( gun ), 0 ).ToString();
		_ammoUnit.Text = "rounds";
		// The tool spawns empty guns with a default AP round for internal safety;
		// until a crate is linked there is no real chambered round, so don't show
		// an "AP" pill. Linked guns show the crate's adopted round.
		_ammoNote.Text = gun.RoundType;
		_ammoNote.SetClass( "hidden", !linked || string.IsNullOrEmpty( gun.RoundType ) );

		double rpm = preview != null && preview.Fireable ? preview.ConfiguredRps * 60.0 : 0.0;
		double baseReload = preview != null && preview.Fireable && preview.ConfiguredRps > 0.0 ? 1.0 / preview.ConfiguredRps : gun.ReloadSeconds;
		double magReload = magazine && gun.MagReloadSeconds > 0f ? gun.MagReloadSeconds : 0.0;
		double reload = baseReload + magReload;
		SetStat( 0, "RPM", rpm > 0.0 ? rpm.ToString( "0.#" ) : "—" );
		SetStat( 1, "Max pen", preview != null && preview.Fireable ? AceInfo.PenetrationShortText( preview, gun.RoundType ) : "—" );
		// Magazine guns pay the ACE MagReload swap on top of the per-round reload
		// once the magazine has been fired (upstream LoadAmmo(MagReload, false));
		// label the total so it matches the RELOADING countdown instead of showing
		// only the shorter per-round time.
		SetStat( 2, magReload > 0.0 ? "Mag reload" : "Reload", reload > 0.0 ? reload.ToString( "0.##" ) + " s" : "—" );

		_tempRow.SetClass( "hidden", false );
		_tempLabel.Text = "Heat";
		float temp = Math.Max( gun.TemperatureC, 20f );
		float maxTemp = gun.MaxHeatC > 1f ? gun.MaxHeatC : 200f;
		float pct = Math.Clamp( temp / maxTemp, 0f, 1f );
		_tempValue.Text = temp.ToString( "0.#" ) + " / " + maxTemp.ToString( "0" ) + " °C";
		_tempFill.Style.Width = Length.Percent( Math.Max( pct * 100f, 1f ) );
		_tempFill.SetClass( "hot", pct >= 0.65f && pct < 0.9f );
		_tempFill.SetClass( "danger", pct >= 0.9f );
	}

	void RenderCrate( AceAmmoCrate crate )
	{
		AceAmmoCrateDef def = crate.Definition;
		AceRoundPreview preview = AceInfo.PreviewForCrate( crate );
		bool isRefill = crate.RoundType == "Refill";
		bool full = crate.Capacity > 0 && crate.AmmoCount >= crate.Capacity;

		string badge = isRefill ? "REFILL" : ( crate.AmmoCount <= 0 ? "EMPTY" : ( full ? "FULL" : "IN USE" ) );
		SetBadge( badge, !isRefill && !full && crate.AmmoCount > 0, badge == "EMPTY" );

		_aimTitle.Text = AceInfo.CrateTitle( crate );
		_aimSub.Text = AceInfo.CrateClassLine( crate );

		_ammoValue.Text = isRefill ? "∞" : crate.AmmoCount + " / " + crate.Capacity;
		_ammoUnit.Text = isRefill ? "refill" : "rounds";
		// Round type is already in the sub line and Round stat; no duplicate pill.
		_ammoNote.SetClass( "hidden", true );

		bool ok = preview != null && preview.Fireable;
		bool missileCrate = AceMissileDatabase.Find( crate.GunId ) != null;
		SetStat( 0, "Round", isRefill ? "Refill" : crate.RoundType );
		SetStat( 1, missileCrate ? "Filler mass" : "Muzzle vel", ok
			? ( missileCrate ? preview.FillerMassKg.ToString( "0.##" ) + " kg" : preview.MuzzleVelMps.ToString( "0" ) + " m/s" )
			: "—" );
		SetStat( 2, "Max pen", ok ? AceInfo.PenetrationShortText( preview, crate.RoundType ) : "—" );
	}

	void RenderRack( AceMissileRack rack )
	{
		AceMissileSpec spec = AceMissileDatabase.Find( rack.MissileId );
		bool empty = rack.LoadedCount <= 0;
		bool linked = rack.HasAnyLinkedStore();
		bool reloading = rack.IsReloading;
		if ( !empty ) SetBadge( "ARMED", false, false );
		else if ( reloading ) SetBadge( "RELOADING", true, false );
		else SetBadge( "EMPTY", linked, !linked );

		_aimTitle.Text = spec != null && !string.IsNullOrEmpty( spec.Name ) ? spec.Name : rack.MissileId;
		string rackLabel = !string.IsNullOrEmpty( rack.RackId ) ? rack.RackId : ( spec != null ? spec.GunClassId : "missile" );
		_aimSub.Text = rackLabel + ( linked ? " · linked" : " · no ammo link" );

		_ammoValue.Text = rack.LoadedCount + " / " + Math.Max( rack.Capacity, 1 );
		_ammoUnit.Text = "loaded";
		// Reload countdown while a tube is loading (mirrors the gun reload timer).
		if ( reloading )
		{
			_ammoNote.Text = "reloading " + rack.ReloadRemainingSeconds.ToString( "0.#" ) + "s";
			_ammoNote.SetClass( "hidden", false );
		}
		else _ammoNote.SetClass( "hidden", true );

		SetStat( 0, "Warhead", string.IsNullOrEmpty( rack.WarheadRoundType ) ? "—" : rack.WarheadRoundType );
		SetStat( 1, "Calibre", spec != null ? spec.CaliberCm.ToString( "0.#" ) + " cm" : "—" );
		SetStat( 2, "Mass", spec != null ? AceInfo.FormatMass( spec.WeightKg ) : "—" );
	}

	// ---------------------------------------------------------------- armor card

	/// <summary>ACE Armor Properties card for a prop with an AceArmor: material, thickness, ductility, health and condition.</summary>
	void RenderArmor( AceArmor armor, string targetName )
	{
		ClearFuelPillStyle();
		_stats.SetClass( "hidden", false );
		_tempRow.SetClass( "hidden", true );

		double health = armor.Health;
		double maxHealth = armor.MaxHealth;
		double armour = armor.ArmourMm;
		double maxArmour = armor.MaxArmourMm;
		bool hasHealth = maxHealth > 0.0;
		bool hasArmour = maxArmour > 0.0;
		bool damaged = ( hasHealth && health + 1e-6 < maxHealth ) || ( hasArmour && armour + 1e-6 < maxArmour );

		string badge = "INTACT";
		bool warn = false;
		bool danger = false;
		if ( armor.IsDestroyed )
		{
			badge = "DESTROYED";
			danger = true;
		}
		else if ( damaged )
		{
			badge = "DAMAGED";
			warn = true;
		}
		else if ( !hasHealth && !hasArmour )
		{
			badge = "NO DATA";
		}
		SetBadge( badge, warn, danger );

		string materialId = armor.MaterialId ?? "";
		string materialShort = MaterialShortId( materialId );
		_aimTitle.Text = targetName;
		_aimSub.Text = MaterialName( materialId );
		_ammoNote.Text = materialShort;
		_ammoNote.SetClass( "hidden", string.IsNullOrEmpty( materialShort ) );

		// Stored armour is current / max millimetres; max equals the applied physical
		// thickness, also shown in the Thickness stat via PhysicalThicknessMm.
		_ammoValue.Text = hasArmour ? FormatMm( armour ) + " / " + FormatMm( maxArmour ) : "—";
		_ammoUnit.Text = "mm armour";

		float thickness = AceArmorActions.PhysicalThicknessMm( armor );
		SetStat( 0, "Thickness", thickness > 0f ? FormatMm( thickness ) + " mm" : "—" );
		SetStat( 1, "Ductility", FormatDuctilityPercent( armor.Ductility ) );
		SetStat( 2, "Health", hasHealth ? FormatHealthPair( health, maxHealth ) : "—" );
	}

	/// <summary>Card for an aimed plain Rigidbody (no AceArmor yet): shows the passive RHA armor derived from its mass/area, which is what a hit resolves against.</summary>
	void RenderPlain( Rigidbody body, string targetName )
	{
		ClearFuelPillStyle();
		_stats.SetClass( "hidden", false );
		_tempRow.SetClass( "hidden", true );

		double armourMm = 0.0;
		double health = 0.0;
		bool ok = body != null && body.GameObject != null && body.GameObject.IsValid()
			&& AceArmorActions.TryDerivePassiveArmor( body.GameObject, out armourMm, out health );

		SetBadge( ok ? "INTACT" : "NO DATA", false, false );
		_aimTitle.Text = targetName;
		_aimSub.Text = ok ? MaterialName( "RHA" ) + " (passive)" : "No derivable armor";
		_ammoNote.Text = ok ? "RHA" : "";
		_ammoNote.SetClass( "hidden", !ok );
		_ammoValue.Text = ok ? FormatMm( armourMm ) : "-";
		_ammoUnit.Text = "mm";
		SetStat( 0, "Thickness", ok ? FormatMm( armourMm ) + " mm" : "-" );
		SetStat( 1, "Ductility", ok ? "0%" : "-" );
		SetStat( 2, "Health", ok ? FormatHealthPair( health, health ) : "-" );
	}

	// ------------------------------------------------------- armor card helpers

	static string TargetName( GameObject target, GameObject hit, string fallback )
	{
		if ( target != null && target.IsValid() && !string.IsNullOrEmpty( target.Name ) ) return target.Name;
		if ( hit != null && hit.IsValid() && !string.IsNullOrEmpty( hit.Name ) ) return hit.Name;
		return fallback;
	}

	static string MaterialName( string materialId )
	{
		AceArmorMaterial material = string.IsNullOrEmpty( materialId ) ? null : AceArmorMaterialDatabase.Find( materialId );
		if ( material != null )
		{
			if ( !string.IsNullOrEmpty( material.Name ) ) return material.Name;
			if ( !string.IsNullOrEmpty( material.Sname ) ) return material.Sname;
			if ( !string.IsNullOrEmpty( material.Id ) ) return material.Id;
		}
		return string.IsNullOrEmpty( materialId ) ? "Unknown material" : materialId;
	}

	static string MaterialShortId( string materialId )
	{
		AceArmorMaterial material = string.IsNullOrEmpty( materialId ) ? null : AceArmorMaterialDatabase.Find( materialId );
		if ( material != null && !string.IsNullOrEmpty( material.Id ) ) return material.Id;
		return materialId ?? "";
	}

	static string FormatMm( double mm )
	{
		if ( double.IsNaN( mm ) || double.IsInfinity( mm ) ) return "—";
		if ( mm < 0.0 ) mm = 0.0;
		return mm.ToString( "0.#" );
	}

	// AceArmor.Ductility is stored as a fraction (-0.8..0.8); AceArmorTool.Ductility
	// is the slider percentage (-80..80). Multiply before formatting the card.
	static string FormatDuctilityPercent( float fraction )
	{
		if ( float.IsNaN( fraction ) || float.IsInfinity( fraction ) ) return "—";
		int value = (int)MathF.Round( fraction * 100f );
		return ( value > 0 ? "+" : "" ) + value + "%";
	}

	static string FormatHealth( double value )
	{
		if ( double.IsNaN( value ) || double.IsInfinity( value ) ) return "—";
		if ( value < 0.0 ) value = 0.0;
		if ( value >= 9999.5 ) return ( value / 1000.0 ).ToString( "0.#" ) + "k";
		if ( value >= 100.0 ) return value.ToString( "0" );
		return value.ToString( "0.#" );
	}

	static string FormatHealthPair( double health, double maxHealth )
	{
		string current = FormatHealth( health );
		string max = FormatHealth( maxHealth );
		if ( current.Length + max.Length + 3 > 9 ) return current + "/" + max;
		return current + " / " + max;
	}
}
