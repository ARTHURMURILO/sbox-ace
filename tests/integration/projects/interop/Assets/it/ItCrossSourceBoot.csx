// Top-level statements run when the script loads (editor and play). Kept in its own file so the
// cross-source class check and this positive log can't affect the interop probe's component class.
Log.Info( "[ItInterop] " + ItCrossSourceProbe.Describe( null, null, null, null ) );
