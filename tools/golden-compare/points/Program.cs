using System;
using System.IO;
using System.Text.Json;

static class Program
{
	static int _checks;
	static int _failures;
	static int _skipped;

	static void Check( bool condition, string message )
	{
		_checks++;
		if ( condition ) return;
		_failures++;
		if ( _failures <= 40 ) Console.WriteLine( "FAIL: " + message );
	}

	static void Approx( double actual, JsonElement expected, string id, string field )
	{
		double e = expected.GetDouble();
		double tol = 1e-9 * Math.Max( 1.0, Math.Max( Math.Abs( actual ), Math.Abs( e ) ) );
		Check( Math.Abs( actual - e ) <= tol, $"{id}.{field}: got {actual:R}, expected {e:R}" );
	}

	static double N( JsonElement obj, string key )
	{
		return obj.TryGetProperty( key, out var v ) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0.0;
	}

	static string S( JsonElement obj, string key )
	{
		return obj.TryGetProperty( key, out var v ) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
	}

	static AcePointsRound RoundFrom( JsonElement roundObj )
	{
		var r = new AcePointsRound();
		r.Type = S( roundObj, "Type" ) ?? "AP";
		r.MaxPen = N( roundObj, "maxPen" );
		r.FrArea = N( roundObj, "FrArea" );
		r.SlugCaliber = N( roundObj, "SlugCaliber" );
		r.BlastMass = N( roundObj, "blastMass" );
		r.Guidance = S( roundObj, "guidance" ) ?? "";
		return r;
	}

	static void Main()
	{
		string path = Path.Combine( AppContext.BaseDirectory, "fixtures", "points_model.json" );
		using var doc = JsonDocument.Parse( File.ReadAllText( path ) );
		var root = doc.RootElement;

		var constants = root.GetProperty( "constants" );
		Check( AcePoints.KGun == 5.408, "kGun constant" );
		Check( AcePoints.KArmor == 0.259845, "kArmor constant" );
		Check( AcePoints.KEng == 1.501, "kEng constant" );
		Check( AcePoints.P50 == 548.5, "P50 constant" );
		Check( AcePoints.Scale == 0.65, "Scale constant" );
		_ = constants;

		int cases = 0;
		foreach ( var c in root.GetProperty( "cases" ).EnumerateArray() )
		{
			string id = S( c, "id" ) ?? "?";
			string fn = S( c, "function_name" ) ?? "";
			var inputs = c.GetProperty( "inputs" );
			var expected = c.GetProperty( "expected" );

			switch ( fn )
			{
				case "PostPenParts":
				{
					var round = RoundFrom( inputs.GetProperty( "round" ) );
					double b, h, bl;
					AcePoints.PostPenParts( round, out b, out h, out bl );
					Approx( b, expected[0], id, "base" );
					Approx( h, expected[1], id, "hole" );
					Approx( bl, expected[2], id, "blast" );
					cases++;
					break;
				}
				case "PostPenMult":
					Approx( AcePoints.PostPenMult( RoundFrom( inputs.GetProperty( "round" ) ) ), expected[0], id, fn ); cases++; break;
				case "LethalityPen":
					Approx( AcePoints.LethalityPen( RoundFrom( inputs.GetProperty( "round" ) ) ), expected[0], id, fn ); cases++; break;
				case "GuidanceMul":
					Approx( AcePoints.GuidanceMul( RoundFrom( inputs.GetProperty( "round" ) ) ), expected[0], id, fn ); cases++; break;
				case "IntrinsicValueMul":
					Approx( AcePoints.IntrinsicValueMul( RoundFrom( inputs.GetProperty( "round" ) ) ), expected[0], id, fn ); cases++; break;
				case "BaseRoundCost":
					Approx( AcePoints.BaseRoundCost( RoundFrom( inputs.GetProperty( "round" ) ) ), expected[0], id, fn ); cases++; break;
				case "GatePen":
					Approx( AcePoints.GatePen( RoundFrom( inputs.GetProperty( "round" ) ) ), expected[0], id, fn ); cases++; break;
				case "RoundScore":
					Approx( AcePoints.RoundScore( RoundFrom( inputs.GetProperty( "round" ) ) ), expected[0], id, fn ); cases++; break;
				case "Gate":
					Approx( AcePoints.Gate( N( inputs, "pen" ) ), expected[0], id, fn ); cases++; break;
				case "MaterialEff":
				{
					string mat = S( inputs, "mat" );
					double ke, chem;
					bool found = AcePoints.TryMaterialEff( mat, out ke, out chem );
					if ( expected[0].ValueKind == JsonValueKind.Null )
					{
						Check( !found, $"{id}: unknown material should not be found" );
					}
					else
					{
						Check( found, $"{id}: material should be found" );
						Approx( ke, expected[0], id, "ke" );
						Approx( chem, expected[1], id, "chem" );
					}
					cases++;
					break;
				}
				case "SustainedRps":
					Approx( AcePoints.SustainedRps( N( inputs, "baseRps" ), N( inputs, "magSize" ), N( inputs, "magReload" ), S( inputs, "gunClass" ), (int)N( inputs, "loaders" ) ), expected[0], id, fn ); cases++; break;
				case "GunCost":
					Approx( AcePoints.GunCost( N( inputs, "sustainedRps" ), N( inputs, "baseRoundCost" ), N( inputs, "threat" ) ), expected[0], id, fn ); cases++; break;
				case "EffectiveMm":
					Approx( AcePoints.EffectiveMm( N( inputs, "armourMm" ), N( inputs, "ke" ), N( inputs, "chem" ) ), expected[0], id, fn ); cases++; break;
				case "ArmorProp":
					Approx( AcePoints.ArmorProp( N( inputs, "effMm" ), N( inputs, "maxHealth" ) ), expected[0], id, fn ); cases++; break;
				case "EngineCost":
					Approx( AcePoints.EngineCost( N( inputs, "hp" ), S( inputs, "fuelType" ) ), expected[0], id, fn ); cases++; break;
				case "CrewCost":
				{
					bool loader = inputs.TryGetProperty( "isLoader", out var lv ) && lv.ValueKind == JsonValueKind.True;
					Approx( AcePoints.CrewCost( loader ), expected[0], id, fn ); cases++; break;
				}
				default:
					_skipped++;
					break;
			}
		}

		Console.WriteLine( $"ACE points golden tests: {cases} cases compared ({_skipped} skipped e.g. IsBetterCandidate)" );
		Console.WriteLine( $"  checks={_checks} failures={_failures}" );
		if ( _failures == 0 ) Console.WriteLine( "ACE points golden tests: PASS" );
		Environment.Exit( _failures == 0 ? 0 : 1 );
	}
}
