using System;

/// <summary>
/// Keeps an ACE entity's own renderer and collider intact while a WmWirePart lives on it.
///
/// Wiremod Port's WmWirePart.UpdateModel calls WmWireParts.SetModel on its GameObject:
/// it replaces the first ModelRenderer under it with the part's box model, rescales that
/// renderer, retints it, and rewrites a root BoxCollider. For a standalone wire part that
/// is correct; on an ACE gun or crate it would overwrite the entity's visuals.
///
/// The guard captures the entity state before the part's first update and restores it
/// only when the renderer or collider exactly matches what Wiremod Port wrote (its part
/// def tint, Model.Cube and Size/50 scale), so a legitimate later ACE model change is
/// never reverted. There is no time window: a long frame hitch can delay the part's
/// first update by seconds, and the signature match is specific enough that a false
/// positive is effectively impossible.
/// </summary>
public sealed class WmAceVisualGuard
{
	GameObject _root;
	Component _part; // WmWirePart when present

	ModelRenderer _renderer;
	Model _model;
	Vector3 _rendererScale;
	Color _tint;

	BoxCollider _collider;
	Vector3 _colliderScale;
	Vector3 _colliderCenter;

	bool _done;

	public void Capture( GameObject root, Component partObj )
	{
		_root = root;
		_part = partObj;
		_done = false;
		if ( root == null || !root.IsValid() ) return;

		_renderer = root.GetComponentInChildren<ModelRenderer>( true );
		if ( _renderer != null )
		{
			_model = _renderer.Model;
			_rendererScale = _renderer.GameObject.LocalScale;
			_tint = _renderer.Tint;
		}

		_collider = root.GetComponent<BoxCollider>();
		if ( _collider != null )
		{
			_colliderScale = _collider.Scale;
			_colliderCenter = _collider.Center;
		}
	}

	public void Restore()
	{
		if ( _done ) return;
		if ( _root == null || !_root.IsValid() ) { _done = true; return; }

		// The part definition may register after the companion started (scene systems
		// are created lazily), so resolve it on demand instead of only at capture.
		var part = _part as WmWirePart;
		WmPartDef def = part != null && part.IsValid() ? part.PartDef : null;
		if ( def == null ) return;

		bool changed = false;

		if ( _renderer != null && _renderer.IsValid() )
		{
			Vector3 writtenScale = def.Size / 50f;
			bool isPartWrite = _renderer.Model == Model.Cube
				&& _renderer.Tint == def.Tint
				&& ( _renderer.GameObject.LocalScale - writtenScale ).Length < 0.0001f;
			if ( isPartWrite )
			{
				if ( _renderer.Model != _model ) { _renderer.Model = _model; changed = true; }
				if ( _renderer.GameObject.LocalScale != _rendererScale ) { _renderer.GameObject.LocalScale = _rendererScale; changed = true; }
				if ( _renderer.Tint != _tint ) { _renderer.Tint = _tint; changed = true; }
			}
		}

		if ( _collider != null && _collider.IsValid() )
		{
			if ( _collider.Scale == def.Size && _collider.Center == Vector3.Zero )
			{
				if ( _collider.Scale != _colliderScale ) { _collider.Scale = _colliderScale; changed = true; }
				if ( _collider.Center != _colliderCenter ) { _collider.Center = _colliderCenter; changed = true; }
			}
		}

		if ( changed ) _done = true;
	}
}
