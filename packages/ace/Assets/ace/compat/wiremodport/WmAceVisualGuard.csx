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
/// whenever the renderer is a Wiremod part box (Model.Cube, tinted with the part def
/// tint) or the collider matches the part's box. There is no time window and no one-shot
/// "done" flag: a long frame hitch can delay the part's first update, and on clients the
/// part's box can be written again after an update or the synced transform can reset
/// the renderer scale it wrote. A client's ModelRenderer.Model is not transform-synced,
/// so without the repeat restore the client would keep Model.Cube and the part tint even
/// though the root scale was put back by the network - which is exactly the
/// "host sees engine, clients see grey-beige boxes" bug.
///
/// Restoring the renderer's Model resets its bodygroups to the model defaults. That is
/// visible on the HMG long-barrel guns: the ACE Menu applies bodygroup 2 = 4 (long barrel)
/// before spawning, Wiremod's first part update replaces the model with its cube, and a
/// model assignment back would silently select the short-barrel default again. The guard
/// therefore captures the renderer's bodygroup mask and restores it with the model.
///
/// Matching on Model.Cube (while the captured ACE model was a real model) is specific:
/// ACE's models are never cubes, and its fallback cube only exists when the model never
/// loaded at all (then _model is already a cube and the guard leaves it alone).
/// </summary>
public sealed class WmAceVisualGuard
{
	GameObject _root;
	Component _part; // WmWirePart when present

	ModelRenderer _renderer;
	Model _model;
	Vector3 _rendererScale;
	Color _tint;
	ulong _bodyGroups;
	bool _hasBodyGroups;

	BoxCollider _collider;
	Vector3 _colliderScale;
	Vector3 _colliderCenter;

	public void Capture( GameObject root, Component partObj )
	{
		_root = root;
		_part = partObj;
		if ( root == null || !root.IsValid() ) return;

		_renderer = root.GetComponentInChildren<ModelRenderer>( true );
		if ( _renderer != null )
		{
			_model = _renderer.Model;
			_rendererScale = _renderer.GameObject.LocalScale;
			_tint = _renderer.Tint;
			try
			{
				_hasBodyGroups = _renderer.HasBodyGroups;
				if ( _hasBodyGroups ) _bodyGroups = _renderer.BodyGroups;
			}
			catch
			{
				_hasBodyGroups = false;
			}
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
		if ( _root == null || !_root.IsValid() ) return;

		// The part definition may register after the companion started (scene systems
		// are created lazily), so resolve it on demand instead of only at capture.
		var part = _part as WmWirePart;
		WmPartDef def = part != null && part.IsValid() ? part.PartDef : null;
		if ( def == null ) return;

		if ( _renderer != null && _renderer.IsValid() && _model != null && _model != Model.Cube )
		{
			// WmWirePart writes Model.Cube to a real ACE model's renderer. Do not depend
			// on its Size/50 scale or on the tint still being present: on a client the
			// synced transform can put the ACE scale back after Wiremod writes it, and a
			// second Wiremod write can land after an earlier restore. A cube here can
			// only be Wiremod's box (ACE's own model was captured as a real model).
			bool isPartWrite = _renderer.Model == Model.Cube;
			if ( isPartWrite )
			{
				_renderer.Model = _model;
				_renderer.GameObject.LocalScale = _rendererScale;
				_renderer.Tint = _tint;
				if ( _hasBodyGroups )
				{
					try { _renderer.BodyGroups = _bodyGroups; }
					catch { }
				}
			}
		}

		if ( _collider != null && _collider.IsValid() )
		{
			if ( _collider.Scale == def.Size && _collider.Center == Vector3.Zero )
			{
				_collider.Scale = _colliderScale;
				_collider.Center = _colliderCenter;
			}
		}
	}
}
