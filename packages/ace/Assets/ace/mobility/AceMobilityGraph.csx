using System;
using System.Collections.Generic;

/// <summary>
/// Pure mobility link graph, from GMod ACE:
///   lua/acf/server/sv_acfbase.lua   ACE_GetAllPhysicalConstraints, ACE_GetAllChildren, ACE_GetLinkedWheels
///   lua/entities/acf_engine/init.lua CalcMassRatio
///
/// Nodes are entities (engine, gearbox, wheel, prop...) with a mass, an optional
/// parent and two kinds of links: physical constraints and drivetrain links. The
/// engine-coupled parts (constraint.GetTable, GetPhysicsObject) are supplied by the
/// caller as plain data, so the graph logic is testable offline and reusable by the
/// runtime components later.
/// </summary>
public sealed class AceMobilityNode
{
	public string Id = "";
	public string Kind = "prop";
	public string ParentId = "";
	public double MassKg;

	/// <summary>Entities joined by a physical constraint (NoCollide constraints are not included).</summary>
	public List<string> ConstraintLinks = new List<string>();

	/// <summary>Drivetrain links: engine to gearbox, gearbox to gearbox or wheel.</summary>
	public List<string> DriveLinks = new List<string>();
}

public sealed class AceMobilityGraph
{
	public List<AceMobilityNode> Nodes = new List<AceMobilityNode>();

	public AceMobilityNode Find( string id )
	{
		if ( string.IsNullOrEmpty( id ) ) return null;
		for ( int i = 0; i < Nodes.Count; i++ )
			if ( Nodes[i].Id == id ) return Nodes[i];
		return null;
	}

	public void Add( AceMobilityNode node )
	{
		if ( node == null || string.IsNullOrEmpty( node.Id ) ) return;
		AceMobilityNode existing = Find( node.Id );
		if ( existing != null ) Nodes.Remove( existing );
		Nodes.Add( node );
	}
}

/// <summary>Mass ratio: physical-constraint mass over the total mass (with parented props).</summary>
public sealed class AceMassRatioResult
{
	public double MassKg;
	public double PhysicalMassKg;
	public double Ratio;
}

public static class AceMobilityGraphMath
{
	/// <summary>ACE_GetAllPhysicalConstraints: every entity reachable through constraints.</summary>
	public static List<string> AllPhysicalConstraints( AceMobilityGraph graph, string startId )
	{
		var result = new List<string>();
		AllPhysicalConstraintsInto( graph, startId, result );
		return result;
	}

	/// <summary>Same, appending to an existing result (upstream passes its table along).</summary>
	public static void AllPhysicalConstraintsInto( AceMobilityGraph graph, string startId, List<string> result )
	{
		if ( graph == null || result == null || string.IsNullOrEmpty( startId ) ) return;
		AceMobilityNode start = graph.Find( startId );
		if ( start == null || result.Contains( startId ) ) return;

		result.Add( startId );
		for ( int i = 0; i < start.ConstraintLinks.Count; i++ )
			AllPhysicalConstraintsInto( graph, start.ConstraintLinks[i], result );
	}

	/// <summary>ACE_GetAllChildren: every parented descendant (upstream uses recursion).</summary>
	public static List<string> AllChildren( AceMobilityGraph graph, string startId )
	{
		var result = new List<string>();
		if ( graph == null || string.IsNullOrEmpty( startId ) ) return result;
		AceMobilityNode start = graph.Find( startId );
		if ( start == null ) return result;

		result.Add( startId );
		for ( int i = 0; i < graph.Nodes.Count; i++ )
		{
			AceMobilityNode node = graph.Nodes[i];
			if ( node.ParentId != startId ) continue;
			List<string> child = AllChildren( graph, node.Id );
			for ( int j = 0; j < child.Count; j++ )
				if ( !result.Contains( child[j] ) ) result.Add( child[j] );
		}
		return result;
	}

	/// <summary>
	/// ACE_GetLinkedWheels: walk gearbox links down the drivetrain tree and return
	/// the leaf entities. A visited set stops loops.
	/// </summary>
	public static List<string> LinkedWheels( AceMobilityGraph graph, string startId )
	{
		var wheels = new List<string>();
		if ( graph == null ) return wheels;
		AceMobilityNode start = graph.Find( startId );
		if ( start == null ) return wheels;

		var toCheck = new List<string>();
		var checkedNodes = new List<string>();
		for ( int i = 0; i < start.DriveLinks.Count; i++ ) toCheck.Add( start.DriveLinks[i] );

		while ( toCheck.Count > 0 )
		{
			string id = toCheck[toCheck.Count - 1];
			toCheck.RemoveAt( toCheck.Count - 1 );
			AceMobilityNode node = graph.Find( id );
			if ( node == null ) continue;

			if ( node.Kind == "gearbox" )
			{
				if ( checkedNodes.Contains( id ) ) continue;
				checkedNodes.Add( id );
				for ( int i = 0; i < node.DriveLinks.Count; i++ )
					if ( !checkedNodes.Contains( node.DriveLinks[i] ) ) toCheck.Add( node.DriveLinks[i] );
			}
			else if ( !wheels.Contains( id ) )
			{
				wheels.Add( id );
			}
		}
		return wheels;
	}

	/// <summary>
	/// acf_engine CalcMassRatio: mass of the physically constrained contraption over
	/// the total mass including parented props. Wheels outside the engine's constraint
	/// tree pull their own contraption in, so a remote engine cannot power a vehicle
	/// for free.
	/// </summary>
	public static AceMassRatioResult MassRatio( AceMobilityGraph graph, string engineId )
	{
		var result = new AceMassRatioResult();
		result.Ratio = 1.0;
		if ( graph == null ) return result;
		AceMobilityNode engine = graph.Find( engineId );
		if ( engine == null ) return result;

		List<string> physEnts = AllPhysicalConstraints( graph, engineId );
		List<string> wheels = LinkedWheels( graph, engineId );

		string check = null;
		for ( int i = 0; i < wheels.Count; i++ )
		{
			if ( physEnts.Contains( wheels[i] ) ) continue;
			check = wheels[i];
			wheels.RemoveAt( i );
			break;
		}

		if ( check != null )
		{
			for ( int i = 0; i < wheels.Count; i++ )
				if ( !physEnts.Contains( wheels[i] ) ) physEnts.Add( wheels[i] );
			AllPhysicalConstraintsInto( graph, check, physEnts );
		}

		var allEnts = new List<string>( physEnts );
		for ( int i = 0; i < physEnts.Count; i++ )
		{
			List<string> children = AllChildren( graph, physEnts[i] );
			for ( int j = 0; j < children.Count; j++ )
				if ( !allEnts.Contains( children[j] ) ) allEnts.Add( children[j] );
		}

		double mass = 0.0;
		double physMass = 0.0;
		for ( int i = 0; i < allEnts.Count; i++ )
		{
			AceMobilityNode node = graph.Find( allEnts[i] );
			if ( node == null ) continue;
			mass += node.MassKg;
			if ( physEnts.Contains( allEnts[i] ) ) physMass += node.MassKg;
		}

		result.MassKg = mass;
		result.PhysicalMassKg = physMass;
		result.Ratio = mass > 0.0 ? physMass / mass : 1.0;
		return result;
	}
}
