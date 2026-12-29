// ACE Armor Properties tool sheet.
//
// Mirrors upstream's ACE Armor Properties layout inside the stock S&box tool
// window: thickness slider, ductility slider, material picker, then the
// selected material's ACE data. Sliders are native S&box SliderControls (the
// thickness slider uses a low-end-fine mapping so 1-100 mm is usable while
// still reaching 5000 mm); presets give exact common thickness/ductility
// values. The sheet follows the stock S&box interface theme (dark default,
// light via the `.sandbox-light` root class; shared palette in ace_ui.scss).
using System;
using System.Collections.Generic;
using System.Globalization;
using Sandbox.UI;

public sealed class AceArmorSheet : Panel
{
	AceArmorTool _tool;
	Scene _scene;

	AceInlineNumber _thickValue;
	AceInlineNumber _ductValue;
	SliderControl _thickSlider;
	SliderControl _ductSlider;
	readonly List<AceInlineNumber> _numberReadouts = new List<AceInlineNumber>();

	public void Bind( AceArmorTool tool )
	{
		_tool = tool;
		_scene = tool != null ? tool.Scene : null;
		StyleSheet.Load( "/ace/ui/ace_ui.scss" );
		AddClass( "ace-sheet" );
		AddClass( "fills-sheet" );
		AddClass( "ace-armor" );
		if ( _tool == null ) return;

		Rebuild();
	}

	public override void Tick()
	{
		base.Tick();
		for ( int i = 0; i < _numberReadouts.Count; i++ )
		{
			AceInlineNumber readout = _numberReadouts[i];
			if ( readout != null && readout.IsValid() && readout.Editing ) readout.TickEditing();
		}
	}

	// ------------------------------------------------------------------ helpers

	Label AddLabel( Panel parent, string className, string text )
	{
		Label label = parent.AddChild<Label>( className );
		if ( label != null ) label.Text = text ?? "";
		return label;
	}

	Panel AddClickable( Panel parent, string className, Action onClick )
	{
		Panel panel = parent.AddChild<Panel>( className );
		if ( panel != null && onClick != null ) panel.AddEventListener( "onclick", onClick );
		return panel;
	}

	void SetLabelText( Label label, string text )
	{
		if ( label == null || !label.IsValid() ) return;
		label.Text = text ?? "";
	}

	static float ThicknessToSlider( float mm )
	{
		mm = Math.Clamp( mm, 1f, 5000f );
		if ( mm <= 100f ) return ( mm - 1f ) / 99f * 60f;
		return 60f + 40f * MathF.Log( mm / 100f ) / MathF.Log( 50f );
	}

	static float ThicknessFromSlider( float pos )
	{
		pos = Math.Clamp( pos, 0f, 100f );
		if ( pos <= 60f ) return MathF.Round( 1f + ( pos / 60f ) * 99f );
		return MathF.Round( 100f * MathF.Pow( 50f, ( pos - 60f ) / 40f ) );
	}

	static string FormatThickness( float mm )
	{
		return mm.ToString( "0.##", CultureInfo.InvariantCulture ) + " mm";
	}

	static string FormatDuctility( float value )
	{
		string text = value.ToString( "0.##", CultureInfo.InvariantCulture );
		return ( value > 0f ? "+" : "" ) + text + "%";
	}

	// --------------------------------------------------------------------- build

	void Rebuild()
	{
		if ( _tool == null ) return;

		DeleteChildren( true );
		_thickValue = null;
		_ductValue = null;
		_thickSlider = null;
		_ductSlider = null;
		_numberReadouts.Clear();

		_tool.ThicknessMm = Math.Clamp( _tool.ThicknessMm, 1f, 5000f );
		_tool.Ductility = Math.Clamp( _tool.Ductility, -80f, 80f );

		AceArmorMaterial selected = AceArmorMaterialDatabase.Find( _tool.MaterialId );
		if ( selected == null )
		{
			selected = AceArmorMaterialDatabase.Get( "RHA" );
			if ( selected != null ) _tool.MaterialId = selected.Id;
		}

		Panel pane = AddChild<Panel>( "pane armor-pane" );
		BuildSliders( pane );
		BuildMaterial( pane, selected );
	}

	void BuildSliders( Panel pane )
	{
		// Thickness: 1-100 mm over the first 60% of the track, 100-5000 mm log
		// mapped over the rest. Presets below give exact common values.
		Panel thickBlock = pane.AddChild<Panel>( "field-block" );
		Panel thickHead = thickBlock.AddChild<Panel>( "slider-head" );
		AddLabel( thickHead, "slider-name", "Thickness" );
		_thickValue = thickHead.AddChild<AceInlineNumber>();
		if ( _thickValue != null ) _numberReadouts.Add( _thickValue );
		if ( _thickValue != null )
		{
			_thickValue.Setup( _tool.ThicknessMm, FormatThickness( _tool.ThicknessMm ), 1f, 5000f, false, "0.######" );
			_thickValue.OnApply = v =>
			{
				if ( _tool == null ) return;
				_tool.ThicknessMm = Math.Clamp( v, 1f, 5000f );
				if ( _thickSlider != null && _thickSlider.IsValid() ) _thickSlider.Value = ThicknessToSlider( _tool.ThicknessMm );
				if ( _thickValue != null && _thickValue.IsValid() ) _thickValue.SetValue( _tool.ThicknessMm, FormatThickness( _tool.ThicknessMm ) );
			};
		}

		_thickSlider = thickBlock.AddChild<SliderControl>( "slider-control" );
		if ( _thickSlider != null )
		{
			_thickSlider.Min = 0f;
			_thickSlider.Max = 100f;
			_thickSlider.Step = 0.1f;
			_thickSlider.Value = ThicknessToSlider( _tool.ThicknessMm );
			_thickSlider.ShowTextEntry = false;
			_thickSlider.ShowRange = false;
			_thickSlider.ShowValueTooltip = false;
			_thickSlider.OnValueChanged = v =>
			{
				if ( _tool == null ) return;
				_tool.ThicknessMm = ThicknessFromSlider( v );
				if ( _thickValue != null && _thickValue.IsValid() ) _thickValue.SetValue( _tool.ThicknessMm, FormatThickness( _tool.ThicknessMm ) );
			};
		}

		Panel thickPresets = thickBlock.AddChild<Panel>( "presets" );
		float[] thicknessPresets = new float[] { 10f, 25f, 50f, 100f, 200f };
		for ( int i = 0; i < thicknessPresets.Length; i++ )
		{
			float picked = thicknessPresets[i];
			bool selected = MathF.Abs( _tool.ThicknessMm - picked ) < 0.5f;
			Panel preset = AddClickable( thickPresets, "preset" + ( selected ? " selected" : "" ), () =>
			{
				if ( _tool == null ) return;
				_tool.ThicknessMm = picked;
				Rebuild();
			} );
			AddLabel( preset, "preset-text", picked.ToString( "0" ) + " mm" );
		}

		// Ductility: linear -80..+80 %.
		Panel ductBlock = pane.AddChild<Panel>( "field-block" );
		Panel ductHead = ductBlock.AddChild<Panel>( "slider-head" );
		AddLabel( ductHead, "slider-name", "Ductility" );
		_ductValue = ductHead.AddChild<AceInlineNumber>();
		if ( _ductValue != null ) _numberReadouts.Add( _ductValue );
		if ( _ductValue != null )
		{
			_ductValue.Setup( _tool.Ductility, FormatDuctility( _tool.Ductility ), -80f, 80f, false, "0.######" );
			_ductValue.OnApply = v =>
			{
				if ( _tool == null ) return;
				_tool.Ductility = Math.Clamp( v, -80f, 80f );
				if ( _ductSlider != null && _ductSlider.IsValid() ) _ductSlider.Value = _tool.Ductility;
				if ( _ductValue != null && _ductValue.IsValid() ) _ductValue.SetValue( _tool.Ductility, FormatDuctility( _tool.Ductility ) );
			};
		}

		_ductSlider = ductBlock.AddChild<SliderControl>( "slider-control" );
		if ( _ductSlider != null )
		{
			_ductSlider.Min = -80f;
			_ductSlider.Max = 80f;
			_ductSlider.Step = 1f;
			_ductSlider.Value = Math.Clamp( _tool.Ductility, -80f, 80f );
			_ductSlider.ShowTextEntry = false;
			_ductSlider.ShowRange = false;
			_ductSlider.ShowValueTooltip = false;
			_ductSlider.OnValueChanged = v =>
			{
				if ( _tool == null ) return;
				_tool.Ductility = Math.Clamp( MathF.Round( v ), -80f, 80f );
				if ( _ductValue != null && _ductValue.IsValid() ) _ductValue.SetValue( _tool.Ductility, FormatDuctility( _tool.Ductility ) );
			};
		}

		Panel ductPresets = ductBlock.AddChild<Panel>( "presets" );
		float[] ductilityPresets = new float[] { -25f, 0f, 25f, 50f };
		for ( int i = 0; i < ductilityPresets.Length; i++ )
		{
			float picked = ductilityPresets[i];
			bool selected = MathF.Abs( _tool.Ductility - picked ) < 0.5f;
			Panel preset = AddClickable( ductPresets, "preset" + ( selected ? " selected" : "" ), () =>
			{
				if ( _tool == null ) return;
				_tool.Ductility = picked;
				Rebuild();
			} );
			AddLabel( preset, "preset-text", FormatDuctility( picked ) );
		}
	}

	void BuildMaterial( Panel pane, AceArmorMaterial selected )
	{
		Panel matBlock = pane.AddChild<Panel>( "field-block" );
		AddLabel( matBlock, "mini-label", "Material" );
		Panel grid = matBlock.AddChild<Panel>( "armor-grid" );

		AceArmorMaterial[] materials = AceArmorMaterialDatabase.All();
		for ( int i = 0; i < materials.Length; i++ )
		{
			AceArmorMaterial mat = materials[i];
			if ( mat == null ) continue;
			string id = mat.Id;
			bool isSelected = selected != null && selected.Id == id;
			Panel tile = AddClickable( grid, "mat-tile" + ( isSelected ? " selected" : "" ), () =>
			{
				if ( _tool == null ) return;
				if ( _tool.MaterialId == id ) return;
				_tool.MaterialId = id;
				AceLog.Info( "AceArmorTool: material = " + id );
				Rebuild();
			} );
			AddLabel( tile, "mat-name", string.IsNullOrEmpty( mat.Sname ) ? id : mat.Sname );
		}

		if ( selected == null ) return;

		double chem = selected.HeatEffectiveness > 0.0 ? selected.HeatEffectiveness : selected.Effectiveness;

		Panel info = pane.AddChild<Panel>( "mat-info" );
		Panel titleRow = info.AddChild<Panel>( "mat-title-row" );
		AddLabel( titleRow, "mat-title", selected.Name ?? selected.Id );
		AddLabel( titleRow, "mat-meta", selected.Id + ( selected.Year > 0 ? " · " + selected.Year : "" ) );
		AddLabel( info, "mat-desc", selected.Desc ?? "" );

		Panel stats = info.AddChild<Panel>( "armor-stats" );
		AddStatRow( stats, "Curve", selected.Curve.ToString( "0.##" ) );
		AddStatRow( stats, "Mass", selected.MassMod.ToString( "0.##" ) + "× RHA" );
		AddStatRow( stats, "Kinetic protection", selected.Effectiveness.ToString( "0.##" ) + "× RHA" );
		AddStatRow( stats, "Chemical protection", chem.ToString( "0.##" ) + "× RHA" );
		AddStatRow( stats, "Year", selected.Year > 0 ? selected.Year.ToString() : "—" );
	}

	void AddStatRow( Panel stats, string name, string value )
	{
		Panel row = stats.AddChild<Panel>( "stat-row" );
		AddLabel( row, "stat-name", name );
		AddLabel( row, "stat-value", value );
	}
}
