using System;
using System.Collections.Generic;
using Sandbox.UI;

/// <summary>
/// Multiplayer asset health for ACE.
///
/// S&box mirrors the host's ACE <em>scripts</em> to joining clients (CodeArchive), but ACE
/// <em>assets</em> (models, textures/materials and the UI stylesheets) only come from the
/// installed ACE Workshop addon that the host advertises through the WorkshopItems table.
/// When that addon is not mounted on a client, ACE scripts still run and physics/constraints
/// still sync, but every custom model fails to load and S&box draws its placeholder/error
/// mesh instead. That is the "white cubes / grey boxes in multiplayer" report.
///
/// This system makes the failure visible and actionable instead of silent:
///  - Host: at play start, checks for files that only exist in the mounted ACE Workshop item
///    (model thumbnails are mounted from the addon, not from the local project) and warns if
///    the addon is not mounted, because clients can only get the assets through that addon.
///  - Client: at play start, checks the core ACE mobility/UI files. If they are missing, or if
///    a spawned ACE entity's renderer has no usable model, it shows an in-game notice with the
///    fix (host enables ACE in Sandbox > Addons before hosting; players subscribe to ACE),
///    logs the exact problem for bug reports, and reports it to the host once over an RPC so
///    the host also knows why clients are seeing placeholders.
///
/// The checks are conservative: a normal host with ACE enabled and clients that received the
/// addon stay silent (only an informational log line is emitted at startup).
/// </summary>
public static class AceAssetHealth
{
	/// <summary>Steam Workshop ID of the ACE addon.</summary>
	public const ulong WorkshopId = 3857938310UL;

	/// <summary>
	/// Files the client needs for mobility visuals and the ACE UI. They exist both in the local
	/// project and in the published Workshop item; missing them means the client never mounted
	/// the ACE addon (or has an old/incomplete copy).
	/// </summary>
	public static readonly string[] ClientCoreAssets = new string[]
	{
		"models/engines/linear_s.vmdl_c",
		"models/engines/b4small.vmdl_c",
		"models/fueltank/fueltank_1x1x1.vmdl_c",
		"ace/ui/ace_ui.scss",
		"ace/ui/ace_hud.scss",
	};

	/// <summary>
	/// Workshop-only markers: S&box generates these thumbnails beside the compiled models inside
	/// the downloaded addon and mounts them with it. They are not part of the local project, so
	/// finding one proves the ACE Workshop item itself is mounted on this host.
	/// </summary>
	public static readonly string[] WorkshopAddonMarkers = new string[]
	{
		"models/engines/b4small.vmdl_c.t.png",
		"models/engines/linear_s.vmdl_c.t.png",
		"models/fueltank/fueltank_1x1x1.vmdl_c.t.png",
	};

	/// <summary>True when a model loaded successfully (not null, valid, and not S&box's error model).</summary>
	public static bool ModelIsUsable( Model model )
	{
		if ( model == null ) return false;
		try
		{
			return model.IsValid() && !model.IsError;
		}
		catch
		{
			return false;
		}
	}

	/// <summary>True when at least one ACE client model file (and the UI stylesheets) is present.</summary>
	public static bool ClientCoreAssetsPresent( out string missing )
	{
		missing = "";
		var missingList = new List<string>();
		for ( int i = 0; i < ClientCoreAssets.Length; i++ )
		{
			string path = ClientCoreAssets[i];
			if ( !MountedFileExists( path ) ) missingList.Add( path );
		}
		if ( missingList.Count == 0 ) return true;
		missing = string.Join( ", ", missingList.ToArray() );
		return false;
	}

	/// <summary>True when the host has the ACE Workshop addon mounted (its generated thumbnails are visible).</summary>
	public static bool HostWorkshopAddonMounted()
	{
		for ( int i = 0; i < WorkshopAddonMarkers.Length; i++ )
		{
			if ( MountedFileExists( WorkshopAddonMarkers[i] ) ) return true;
		}
		return false;
	}

	static bool MountedFileExists( string path )
	{
		try
		{
			return FileSystem.Mounted.FileExists( path );
		}
		catch
		{
			return false;
		}
	}

	/// <summary>
	/// Called on a client when it detects missing ACE assets. The RPC lets the host know why
	/// clients are seeing placeholder models even though ACE scripts and physics are working.
	/// </summary>
	[Rpc.Host( NetFlags.Reliable )]
	public static void ReportMissingAssets( string detail )
	{
		if ( !Networking.IsHost ) return;
		var scene = Game.ActiveScene;
		if ( scene == null ) return;
		var health = scene.GetSystem<AceAssetHealthSystem>();
		if ( health != null ) health.OnClientReportedMissing( Rpc.Caller, detail );
	}
}

/// <summary>Per-scene asset health checks and host/client notifications. See <see cref="AceAssetHealth"/>.</summary>
public sealed class AceAssetHealthSystem : GameObjectSystem
{
	const float StartupDelay = 2f;
	const float NoticeCooldown = 20f;
	const float BannerSeconds = 60f;
	const string ClientNotice = "ACE models are missing on this client. Ask the host to enable ACE in Sandbox > Addons before hosting; subscribe to ACE on the Steam Workshop and rejoin.";
	const string HostNotice = "ACE Workshop addon not detected on the host. If you host, clients will see placeholder models. Enable ACE in Sandbox > Addons before hosting (everyone should subscribe to ACE).";

	readonly HashSet<Guid> _notifiedClients = new();

	AceWorld _world;
	bool _wired;
	bool _startupChecked;
	bool _auditPending;
	float _elapsed;
	float _auditAt;
	float _lastClientNoticeAt = -1000f;
	bool _clientNoticeShown;
	bool _hostReported;
	bool _hostStartupNoticeShown;
	Panel _banner;
	float _bannerHideAt;

	public AceAssetHealthSystem( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.StartUpdate, 520, Tick, "ACE asset health" );
	}

	void Tick()
	{
		if ( !Game.IsPlaying || Scene == null || Scene.IsEditor || Scene != Game.ActiveScene ) return;

		_elapsed += Time.Delta;
		EnsureWired();

		if ( !_startupChecked && _elapsed >= StartupDelay )
		{
			_startupChecked = true;
			RunStartupCheck();
		}

		if ( _auditPending && _elapsed >= _auditAt )
		{
			_auditPending = false;
			AuditEntities();
		}

		if ( _banner != null && _banner.IsValid() && _elapsed >= _bannerHideAt )
		{
			_banner.Delete( true );
			_banner = null;
		}
	}

	void EnsureWired()
	{
		if ( _wired ) return;
		_world = Scene.GetSystem<AceWorld>();
		if ( _world == null ) return;
		_world.EntityAdded += OnEntityAdded;
		_wired = true;
	}

	void OnEntityAdded( AceEntity entity )
	{
		if ( Networking.IsHost ) return;
		// Let the rest of the deserialized object settle (renderer + model) before auditing.
		_auditPending = true;
		_auditAt = _elapsed + 0.75f;
	}

	void RunStartupCheck()
	{
		if ( Networking.IsHost )
		{
			if ( AceAssetHealth.HostWorkshopAddonMounted() )
			{
				AceLog.Info( "Asset check: ACE Workshop addon mounted on host." );
				return;
			}
			AceLog.Warning( "Asset check: ACE Workshop addon is not mounted on this host. Clients joining this server will get ACE scripts but not ACE models/stylesheets unless they already have the addon mounted; they will see placeholder/error models. Host fix: subscribe to ACE on the Workshop (" + AceAssetHealth.WorkshopId + "), enable it in Sandbox > Addons, restart S&box, then host. " + HostNotice );
			ShowHostNotice( HostNotice );
			return;
		}

		if ( !Networking.IsClient ) return;

		string missing;
		if ( AceAssetHealth.ClientCoreAssetsPresent( out missing ) )
		{
			AceLog.Info( "Asset check: client ACE assets present." );
			// Existing scene ACE entities are not announced through EntityAdded once this system
			// starts; audit them once as well so partial/incomplete installs are caught too.
			_auditPending = true;
			_auditAt = _elapsed + 0.75f;
		}
		else
		{
			ReportMissing( "core ACE client assets missing: " + missing );
		}
	}

	void AuditEntities()
	{
		if ( Networking.IsHost || _world == null ) return;
		if ( !_world.IsValid ) return;

		IReadOnlyList<AceEntity> entities = _world.All;
		if ( entities == null ) return;

		for ( int i = 0; i < entities.Count; i++ )
		{
			AceEntity entity = entities[i];
			if ( entity == null ) continue;
			GameObject root = entity.GameObject;
			if ( root == null || !root.IsValid() ) continue;

			string problem = FindBrokenRenderer( root );
			if ( problem != null )
			{
				ReportMissing( problem );
				return;
			}
		}
	}

	static string FindBrokenRenderer( GameObject root )
	{
		ModelRenderer[] renderers = root.GetComponentsInChildren<ModelRenderer>( true );
		for ( int i = 0; i < renderers.Length; i++ )
		{
			ModelRenderer renderer = renderers[i];
			if ( renderer == null || !renderer.Enabled ) continue;
			if ( !AceAssetHealth.ModelIsUsable( renderer.Model ) )
				return "ACE object '" + root.Name + "' has a ModelRenderer model that failed to load";
		}

		SkinnedModelRenderer[] skinned = root.GetComponentsInChildren<SkinnedModelRenderer>( true );
		for ( int i = 0; i < skinned.Length; i++ )
		{
			SkinnedModelRenderer renderer = skinned[i];
			if ( renderer == null || !renderer.Enabled ) continue;
			if ( !AceAssetHealth.ModelIsUsable( renderer.Model ) )
				return "ACE object '" + root.Name + "' has a SkinnedModelRenderer model that failed to load";
		}

		return null;
	}

	void ReportMissing( string detail )
	{
		if ( Networking.IsHost ) return;

		if ( !_hostReported )
		{
			_hostReported = true;
			AceLog.Warning( "Client asset check failed: " + detail + ". The client has ACE scripts but not the ACE model assets. Host fix: enable ACE in Sandbox > Addons before hosting so S&box sends the Workshop addon to clients; client fix: subscribe to ACE on the Workshop (" + AceAssetHealth.WorkshopId + ") and enable it, then rejoin. " + ClientNotice );
			try
			{
				AceAssetHealth.ReportMissingAssets( detail );
			}
			catch ( Exception ex )
			{
				AceLog.Warning( "Could not report missing ACE assets to host: " + ex.Message );
			}
		}

		if ( !_clientNoticeShown || _elapsed - _lastClientNoticeAt >= NoticeCooldown )
		{
			_clientNoticeShown = true;
			_lastClientNoticeAt = _elapsed;
			ShowWarningBanner(
				"ACE addon assets are missing on this client",
				"Ask the host to enable ACE in Sandbox > Addons before hosting, and subscribe to ACE on the Steam Workshop (3857938310). Then rejoin. ACE models will stay as placeholders until both sides have the addon.",
				ClientNotice );
		}
	}

	void ShowHostNotice( string text )
	{
		if ( _hostStartupNoticeShown ) return;
		_hostStartupNoticeShown = true;
		ShowWarningBanner(
			"ACE Workshop addon is not enabled on this host",
			"Clients joining will see placeholder models instead of ACE models. Enable ACE in Sandbox > Addons before starting the lobby (everyone should subscribe to ACE on the Steam Workshop, id 3857938310).",
			text );
	}

	/// <summary>Host-side receiver for <see cref="AceAssetHealth.ReportMissingAssets"/>.</summary>
	public void OnClientReportedMissing( Connection caller, string detail )
	{
		if ( !Networking.IsHost || caller == null ) return;
		if ( _notifiedClients.Contains( caller.Id ) ) return;
		_notifiedClients.Add( caller.Id );

		string who = caller.DisplayName;
		if ( string.IsNullOrEmpty( who ) ) who = "A client";
		AceLog.Warning( "Client '" + who + "' reports missing ACE assets (" + detail + "). Host fix: enable ACE in Sandbox > Addons before hosting so S&box sends the ACE Workshop addon (" + AceAssetHealth.WorkshopId + ") to clients; that player may also need to subscribe to ACE and enable it in Sandbox > Addons." );
		ShowWarningBanner(
			who + " is missing ACE models",
			"Ask them to subscribe to ACE on the Steam Workshop and enable it in Sandbox > Addons. Also make sure ACE is enabled on this host before starting the lobby so S&box sends the addon to clients.",
			who + " is missing ACE models. Enable ACE in Sandbox > Addons and rehost so S&box sends it to clients." );
	}

	/// <summary>
	/// Shows a style-independent warning banner in the stock Sandbox HUD. We do not use ACE's
	/// own stylesheet here because the missing-assets case is exactly when that stylesheet is
	/// unavailable. Falls back to a Sandbox notice if no HUD panel exists yet.
	/// </summary>
	void ShowWarningBanner( string title, string detail, string fallbackNotice )
	{
		bool shown = false;
		try
		{
			shown = AddBannerPanel( title, detail );
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "Could not create ACE asset warning banner: " + ex.Message );
		}
		if ( !shown ) AceNotify.Fail( Connection.Local, "warning", fallbackNotice, BannerSeconds );
	}

	bool AddBannerPanel( string title, string detail )
	{
		if ( Scene == null || !Scene.IsValid() ) return false;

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
		if ( hud == null || !hud.IsValid() ) return false;
		Panel root = hud.GetPanel();
		if ( root == null ) return false;

		if ( _banner != null && _banner.IsValid() ) _banner.Delete( true );
		_banner = root.AddChild<Panel>();
		if ( _banner == null ) return false;

		SetStyle( _banner, "position", "absolute" );
		SetStyle( _banner, "top", "24px" );
		SetStyle( _banner, "left", "20%" );
		SetStyle( _banner, "width", "60%" );
		SetStyle( _banner, "padding", "12px 18px" );
		SetStyle( _banner, "background-color", "rgba(20, 20, 20, 0.93)" );
		SetStyle( _banner, "border", "2px solid #ffb347" );
		SetStyle( _banner, "border-radius", "8px" );
		SetStyle( _banner, "flex-direction", "column" );
		SetStyle( _banner, "align-items", "center" );
		SetStyle( _banner, "pointer-events", "none" );
		SetStyle( _banner, "z-index", "9999" );

		Label titleLabel = _banner.AddChild<Label>();
		if ( titleLabel != null )
		{
			titleLabel.Text = title;
			SetStyle( titleLabel, "color", "#ffd27a" );
			SetStyle( titleLabel, "font-size", "20px" );
			SetStyle( titleLabel, "font-weight", "bold" );
			SetStyle( titleLabel, "text-align", "center" );
			SetStyle( titleLabel, "white-space", "normal" );
		}

		Label detailLabel = _banner.AddChild<Label>();
		if ( detailLabel != null )
		{
			detailLabel.Text = detail;
			SetStyle( detailLabel, "color", "#ffffff" );
			SetStyle( detailLabel, "font-size", "16px" );
			SetStyle( detailLabel, "text-align", "center" );
			SetStyle( detailLabel, "white-space", "normal" );
			SetStyle( detailLabel, "margin-top", "6px" );
		}

		_bannerHideAt = _elapsed + BannerSeconds;
		return true;
	}

	static void SetStyle( Panel panel, string property, string value )
	{
		if ( panel == null || panel.Style == null ) return;
		try
		{
			panel.Style.Set( property, value );
		}
		catch
		{
		}
	}
}
