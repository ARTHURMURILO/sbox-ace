/// <summary>
/// Tag names and helpers for ACE parts. S&box tags are networked strings on GameObjects and
/// are the public way to classify physics objects (the installed API has no collision-layer
/// enum; project collision rules can match on tags). Keep tag strings stable: tools, dupes
/// and other addons look them up by name.
/// </summary>
public static class AceTags
{
	/// <summary>Tag on every root prop that carries an ACE component (or is part of an ACE contraption).</summary>
	public const string Ace = "ace";

	/// <summary>Root props that must not be stacked/copied as ordinary props (guns, engines, seats, ...).</summary>
	public const string NoStack = "nostack";

	/// <summary>Tag used by tools for constraint entities they create inside an ACE contraption.</summary>
	public const string Constraint = "ace_constraint";

	/// <summary>Tag stock sandbox tools (Remover) require before they will delete an object.</summary>
	public const string Removable = "removable";

	/// <summary>Adds the ACE root tag to a GameObject.</summary>
	public static void Mark( GameObject go )
	{
		if ( go.IsValid() ) go.Tags.Add( Ace );
	}

	/// <summary>Allows stock tools (Remover) to delete this root, like a stock-spawned prop.</summary>
	public static void MarkRemovable( GameObject go )
	{
		if ( go.IsValid() ) go.Tags.Add( Removable );
	}

	/// <summary>True when the object itself carries the ACE root tag.</summary>
	public static bool IsMarked( GameObject go )
	{
		return go.IsValid() && go.Tags.Has( Ace );
	}

	/// <summary>True when the object, or an ancestor, carries the ACE root tag.</summary>
	public static bool IsAcePart( GameObject go )
	{
		if ( !go.IsValid() ) return false;
		if ( go.Tags.Has( Ace ) ) return true;
		return go.GetComponentInParent<AceEntity>( true ).IsValid();
	}

	/// <summary>Marks a root prop that holds a unique ACE component so stackers leave it alone.</summary>
	public static void MarkNoStack( GameObject go )
	{
		if ( go.IsValid() ) go.Tags.Add( NoStack );
	}

	/// <summary>True when the root is protected from stacking.</summary>
	public static bool IsNoStack( GameObject go )
	{
		return go.IsValid() && go.Tags.Has( NoStack );
	}
}
