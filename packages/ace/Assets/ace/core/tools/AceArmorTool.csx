using System;
using System.Linq;
using Sandbox.UI;

/// <summary>
/// ACE Armor Properties tool (upstream acearmorprop parity). Aim at an ACE armor prop (or any
/// rigidbody prop) and: left-click applies Material/Ductility/Thickness (adding AceArmor to
/// plain props and setting body mass from the ACE thickness formula), right-click copies the
/// aimed armor's settings into the panel, Reload reports contraption information. All armor
/// settings live here, not on the ACE Menu tool. Host RPCs with ownership/access checks via
/// AceArmorActions. In-place edits are not engine-undoable (stock undo only removes created
/// objects), so no undo entry is made for edits — noted in logs/report.
/// </summary>
[Icon( "shield" )]
[Title( "ACE Armor Properties" )]
[ClassName( "ace_armor" )]
[Group( "#tool.group.building" )]
public sealed class AceArmorTool : ToolMode, ICustomSettingsSheet
{
	[Property, Title( "Armor material (RHA/CHA/Cer/Alum/ERA/DU/Rub/Texto/Ti)" )]
	public string MaterialId { get; set; } = "RHA";

	[Property, Title( "Thickness (mm)" ), Range( 1f, 5000f ), Step( 1f )]
	public float ThicknessMm { get; set; } = 25f;

	[Property, Title( "Ductility (-80..80)" ), Range( -80f, 80f ), Step( 1f )]
	public float Ductility { get; set; }

	SelectionPoint _aim;
	GameObject _aimedRoot;
	AceArmor _aimedArmor;
	TimeSince _lastStatusLog = 1f;

	public override string Description => "Applies ACE armor material, thickness and ductility to the aimed prop. RMB copies its settings; E reports contraption info.";

	public override string PrimaryAction => "Apply armor";

	public override string SecondaryAction => "Copy settings";

	public override string ReloadAction => "Contraption info";

	protected override string ToolgunScreenText => ( MaterialId ?? "RHA" ) + " " + ThicknessMm.ToString( "0.##" ) + "mm";

	/// <summary>
	/// Custom ACE Armor Properties sheet: thickness and ductility sliders with presets,
	/// a material picker and the selected material's ACE data, in the stock S&box light
	/// tool window. Applying/copying stays on the tool's normal primary/secondary actions.
	/// </summary>
	public void BuildSettingsSheet( Panel body )
	{
		body.Style.PaddingLeft = 0f;
		body.Style.PaddingRight = 0f;
		body.Style.PaddingTop = 0f;
		body.Style.PaddingBottom = 0f;
		body.Style.FlexGrow = 1f;
		body.Style.MinHeight = 0f;
		var sheet = body.AddChild<AceArmorSheet>();
		sheet.Bind( this );
	}

	static string MaterialInfoText( AceArmorMaterial selected )
	{
		if ( selected == null ) return "";
		double chem = selected.HeatEffectiveness > 0.0 ? selected.HeatEffectiveness : selected.Effectiveness;
		return selected.Name + " — " + selected.Desc
			+ "\nCurve: " + selected.Curve.ToString( "0.##" )
			+ " | Mass scale: " + selected.MassMod.ToString( "0.##" ) + "x RHA"
			+ " | Kinetic protection: " + selected.Effectiveness.ToString( "0.##" ) + "x RHA"
			+ " | Chemical protection: " + chem.ToString( "0.##" ) + "x RHA"
			+ " | Year: " + selected.Year;
	}

	static void AddPickButton( Panel body, string text, Action pick )
	{
		var button = body.AddChild<Panel>( "sheet-row" ).AddChild<Button>( "menu-control inspector-field" );
		button.Text = text;
		button.Style.FlexGrow = 1;
		button.AddEventListener( "onclick", pick );
	}

	protected override void OnStart()
	{
		base.OnStart();
		RegisterAction( ToolInput.Primary, () => "Apply armor settings", ApplyAtAim );
		RegisterAction( ToolInput.Secondary, () => "Copy armor settings", ReadAtAim );
		RegisterAction( ToolInput.Reload, () => "Get information about contraption", ShowInfoAtAim );
	}

	public override void OnControl()
	{
		base.OnControl();

		_aim = TraceSelect();
		_aimedRoot = null;
		_aimedArmor = null;
		if ( _aim.IsValid() && _aim.GameObject != null && _aim.GameObject.IsValid() )
		{
			_aimedArmor = _aim.GameObject.GetComponentInParent<AceArmor>( true );
			if ( _aimedArmor != null && _aimedArmor.IsValid() )
				_aimedRoot = _aimedArmor.GameObject;
			else if ( _aim.GameObject.GetComponent<Rigidbody>() != null )
				_aimedRoot = _aim.GameObject;
		}

		IsValidState = _aimedRoot != null;

		if ( !IsProxy && _lastStatusLog > 2f )
		{
			_lastStatusLog = 0f;
			if ( _aimedArmor != null )
			{
				var bd = AcePoints.ComputeForPart( _aimedRoot );
				AceLog.Info( "AceArmorTool: " + AceArmorActions.FormatStatus( _aimedArmor ) + " | " + AcePoints.Describe( bd ) );
			}
			else if ( _aimedRoot != null )
				AceLog.Info( "AceArmorTool: aimed plain rigidbody — left-click to apply ACE armor" );
		}
	}

	void ApplyAtAim()
	{
		if ( IsProxy || _aimedRoot == null )
		{
			if ( !IsProxy ) AceLog.Info( "AceArmorTool: aim at an ACE armor prop or rigidbody prop first (then left-click)" );
			return;
		}
		RequestApply( _aimedRoot, MaterialId, Ductility / 100f, ThicknessMm );
		ShootEffects( _aim );
	}

	void ReadAtAim()
	{
		if ( IsProxy ) return;
		if ( _aimedArmor == null )
		{
			AceLog.Info( "AceArmorTool: no ACE armor under the crosshair to read" );
			return;
		}
		MaterialId = _aimedArmor.MaterialId;
		Ductility = _aimedArmor.Ductility * 100f;
		ThicknessMm = Math.Clamp( AceArmorActions.PhysicalThicknessMm( _aimedArmor ), 1f, 5000f );
		AceLog.Info( $"AceArmorTool: copied into panel material={MaterialId} thickness={ThicknessMm:0.#}mm ductility={Ductility:0} — " + AceArmorActions.FormatStatus( _aimedArmor ) );
		ShootEffects( _aim );
	}

	void ShowInfoAtAim()
	{
		if ( IsProxy ) return;
		if ( _aimedRoot == null )
		{
			AceLog.Info( "AceArmorTool: aim at a prop first to get contraption information" );
			return;
		}
		var breakdown = AcePoints.ComputeForPart( _aimedRoot );
		var graph = Scene.GetSystem<AceContraptionGraph>();
		var contraption = graph != null ? graph.GetContraption( _aimedRoot ) : null;
		int parts = contraption != null ? contraption.Count : 1;
		AceLog.Info( $"AceArmorTool: contraption info — parts={parts} " + AcePoints.Describe( breakdown ) );
		if ( _aimedArmor != null ) AceLog.Info( "AceArmorTool: armor — " + AceArmorActions.FormatStatus( _aimedArmor ) );
		ShootEffects( _aim );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void RequestApply( GameObject root, string materialId, float ductility, float thicknessMm )
	{
		if ( root == null || !root.IsValid() ) return;
		if ( !FireToolAction( ToolInput.Primary, true ) ) return;

		AceArmor armor = null;
		string ensureError = "";
		if ( !AceArmorActions.EnsureArmor( root, Rpc.Caller, out armor, out ensureError ) )
		{
			AceLog.Warning( "AceArmorTool: cannot apply armor: " + ensureError );
			return;
		}

		string applyError = "";
		if ( AceArmorActions.ApplyArmorWithThickness( armor, materialId, ductility, thicknessMm, Rpc.Caller, out applyError ) )
			AceLog.Info( $"AceArmorTool: applied '{root.Name}' — " + AceArmorActions.FormatStatus( armor ) + " (in-place edit; not engine-undoable)" );
		else
			AceLog.Warning( "AceArmorTool: apply failed: " + applyError );
		FirePostToolAction( ToolInput.Primary );
	}
}
