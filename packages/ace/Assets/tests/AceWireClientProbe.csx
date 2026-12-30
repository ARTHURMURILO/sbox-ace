// Manual two-client diagnostic for Wiremod Port's WmWirePart model overwrite.
// Host spawns this alongside wired ACE parts (names starting "ACE Line"); each machine
// logs the renderer state of those parts at a few times, so the client's log shows
// whether the ACE model survived or WmWirePart replaced it with its tinted cube.
using System;
using System.Text;

public sealed class AceWireClientProbe : Component
{
	readonly float[] _times = new float[] { 2f, 5f, 10f, 16f };
	float _elapsed;
	int _next;

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _next >= _times.Length ) return;
		_elapsed += Time.Delta;
		if ( _elapsed < _times[_next] ) return;
		float at = _times[_next];
		_next++;

		var sb = new StringBuilder();
		sb.Append( "[AceWireProbe] t=" ).Append( at.ToString( "0.#" ) ).Append( " side=" ).Append( Networking.IsHost ? "host" : "client" );
		Scene scene = Game.ActiveScene;
		if ( scene == null ) { Log.Info( sb.ToString() ); return; }

		foreach ( GameObject go in scene.GetAllObjects( true ) )
		{
			if ( go == null || !go.IsValid() || !go.Name.StartsWith( "ACE Line" ) ) continue;
			ModelRenderer renderer = go.GetComponentInChildren<ModelRenderer>( true );
			BoxCollider collider = go.GetComponent<BoxCollider>();
			sb.Append( "\n  " ).Append( go.Name );
			if ( renderer == null || renderer.Model == null )
			{
				sb.Append( " renderer=null" );
			}
			else
			{
				Model model = renderer.Model;
				sb.Append( " cube=" ).Append( model == Model.Cube );
				sb.Append( " error=" ).Append( model.IsError );
				sb.Append( " tint=" ).Append( renderer.Tint.r.ToString( "0.00" ) ).Append( "," ).Append( renderer.Tint.g.ToString( "0.00" ) ).Append( "," ).Append( renderer.Tint.b.ToString( "0.00" ) );
				sb.Append( " localScale=" ).Append( renderer.GameObject.LocalScale.x.ToString( "0.00" ) ).Append( "," ).Append( renderer.GameObject.LocalScale.y.ToString( "0.00" ) ).Append( "," ).Append( renderer.GameObject.LocalScale.z.ToString( "0.00" ) );
				sb.Append( " bounds=" ).Append( model.Bounds.Size.x.ToString( "0.0" ) ).Append( "," ).Append( model.Bounds.Size.y.ToString( "0.0" ) ).Append( "," ).Append( model.Bounds.Size.z.ToString( "0.0" ) );
			}
			if ( collider != null )
				sb.Append( " box=" ).Append( collider.Scale.x.ToString( "0.0" ) ).Append( "," ).Append( collider.Scale.y.ToString( "0.0" ) ).Append( "," ).Append( collider.Scale.z.ToString( "0.0" ) );
			sb.Append( " wired=" ).Append( go.GetComponent<WmAceEngine>() != null || go.GetComponent<WmAceGearbox>() != null || go.GetComponent<WmAceFuelTank>() != null || go.GetComponent<WmAceGun>() != null );
			sb.Append( " ace=" ).Append( go.GetComponent<AceEngineComponent>() != null || go.GetComponent<AceGearboxComponent>() != null || go.GetComponent<AceFuelTankComponent>() != null || go.GetComponent<AceGun>() != null );
		}

		Log.Info( sb.ToString() );
	}
}
