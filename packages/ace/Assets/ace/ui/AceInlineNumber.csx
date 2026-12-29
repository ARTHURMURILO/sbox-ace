using System;
using System.Globalization;
using Sandbox.UI;

/// <summary>
/// Click-to-edit numeric readout shared by the ACE tool sheets (ACE Menu and Armor Properties).
/// The panel itself is a padded hitbox with a cursor/text affordance; clicking swaps the value
/// label for an inline numeric TextEntry at the same spot (the current value shows as a
/// placeholder). Enter or losing focus commits; empty/invalid input just closes without changing
/// the value. Typed values are clamped to the owner's range but not snapped to
/// SliderControl.Step, so manual entry can be finer than the slider (up to 6 decimals). The owner
/// supplies OnApply to update the model and sync its slider handle/readouts; SetValue is called
/// whenever the value changes by dragging or programmatically.
/// </summary>
public sealed class AceInlineNumber : Panel
{
	public Action<float> OnApply;
	public float Min = 0f;
	public float Max = 1f;
	public bool WholeNumbers;
	public string EditFormat = "0.######";

	Label _label;
	TextEntry _entry;
	float _value;
	bool _editing;
	int _grace;
	// Text snapshot from the last frame the entry had focus. TextEntry normalizes empty numeric
	// text to "0" when it blurs, so focus-loss commits must use the user's last typed text rather
	// than the post-blur Entry.Text (otherwise clicking away without typing sets the value to 0).
	string _lastText = "";

	public bool Editing => _editing;

	/// <summary>Configure the readout before first display. display is the formatted text (may include unit).</summary>
	public void Setup( float value, string display, float min, float max, bool wholeNumbers, string editFormat )
	{
		_value = value;
		Min = min;
		Max = max;
		WholeNumbers = wholeNumbers;
		EditFormat = string.IsNullOrEmpty( editFormat ) ? "0.######" : editFormat;
		AddClass( "slider-val-btn" );
		_label = AddChild<Label>( "slider-val" );
		if ( _label != null ) _label.Text = display ?? "";
		AddEventListener( "onclick", () => BeginEdit() );
	}

	/// <summary>Update the editable range/format (used by loadout rows whose bounds change with the round).</summary>
	public void SetRange( float min, float max, bool wholeNumbers, string editFormat )
	{
		Min = min;
		Max = max;
		WholeNumbers = wholeNumbers;
		if ( !string.IsNullOrEmpty( editFormat ) ) EditFormat = editFormat;
	}

	/// <summary>Update the displayed and editable value (called on slider drags, resets and live format changes).</summary>
	public void SetValue( float value, string display )
	{
		_value = value;
		if ( _label != null && _label.IsValid() ) _label.Text = display ?? "";
		if ( _editing && _entry != null && _entry.IsValid() && string.IsNullOrEmpty( _entry.Text ) )
			_entry.Placeholder = FormatEdit( value );
	}

	/// <summary>Poll keyboard/focus while editing; called from the owning sheet's Tick for its readouts.</summary>
	public void TickEditing()
	{
		if ( !_editing ) return;
		if ( _entry == null || !_entry.IsValid() ) { CloseEntry(); return; }
		if ( _entry.HasFocus ) _lastText = _entry.Text ?? "";
		if ( _grace > 0 )
		{
			_grace--;
			// A second readout clicked while another editor is open can steal focus before the
			// old editor closes; keep asking for focus during the short grace window.
			if ( !_entry.HasFocus ) _entry.Focus();
			return;
		}
		if ( Input.Keyboard.Pressed( "enter" ) || Input.Keyboard.Pressed( "return" ) )
		{
			Commit( _lastText );
			return;
		}
		if ( !_entry.HasFocus ) Commit( _lastText );
	}

	void BeginEdit()
	{
		if ( _editing ) return;
		_editing = true;
		_grace = 3;
		_lastText = "";
		AddClass( "editing" );
		if ( _label != null && _label.IsValid() ) _label.SetClass( "hidden", true );
		_entry = AddChild<TextEntry>( "slider-entry" );
		if ( _entry == null ) { CloseEntry(); return; }
		// Numeric=false on purpose: numeric TextEntry normalizes an empty field to "0" on blur,
		// which made "click a value, then click elsewhere without typing" commit 0. Validation and
		// range clamping happen in Commit instead (bad input simply reverts to the old value).
		_entry.Numeric = false;
		_entry.Placeholder = FormatEdit( _value );
		_entry.Text = "";
		_entry.Focus();
	}

	void Commit( string rawText )
	{
		if ( !_editing ) return;
		string raw = ( rawText ?? "" ).Trim();
		float parsed = 0f;
		bool hasValue = false;
		if ( raw.Length > 0 )
		{
			hasValue = TryParseNumber( raw, out parsed );
		}
		if ( hasValue && ( float.IsNaN( parsed ) || float.IsInfinity( parsed ) ) ) hasValue = false;
		if ( hasValue )
		{
			if ( WholeNumbers ) parsed = MathF.Round( parsed );
			parsed = MathF.Round( parsed, 6 );
			parsed = Math.Clamp( parsed, Min, Max );
		}
		CloseEntry();
		if ( !hasValue ) return;
		_value = parsed;
		if ( OnApply != null ) OnApply( parsed );
	}

	void CloseEntry()
	{
		_editing = false;
		RemoveClass( "editing" );
		if ( _entry != null && _entry.IsValid() )
		{
			_entry.Blur();
			_entry.Delete( true );
		}
		_entry = null;
		if ( _label != null && _label.IsValid() ) _label.SetClass( "hidden", false );
	}

	string FormatEdit( float value )
	{
		string format = string.IsNullOrEmpty( EditFormat ) ? "0.######" : EditFormat;
		return value.ToString( format, CultureInfo.InvariantCulture );
	}

	static bool TryParseNumber( string raw, out float value )
	{
		value = 0f;
		if ( float.TryParse( raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value ) ) return true;
		if ( raw.Contains( "," ) )
		{
			string swapped = raw.Replace( ",", "." );
			return float.TryParse( swapped, NumberStyles.Float, CultureInfo.InvariantCulture, out value );
		}
		return false;
	}
}
