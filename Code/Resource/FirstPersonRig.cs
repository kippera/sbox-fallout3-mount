using Fallout.Formats;

namespace Fallout;

/// <summary>
/// Fallout 3's first-person skeleton (meshes\characters\_1stperson\skeleton.nif): a whole body the game animates
/// from the eye. Poses it from a first-person animation and gives each bone as seen from the eye ("Camera1st"), in
/// inches and s&amp;box axes (forward +X, left +Y, up +Z). The game's forward is +Y, so it's turned a quarter right.
/// </summary>
internal sealed class FirstPersonRig
{
	public const string File = "meshes\\characters\\_1stperson\\skeleton.nif";
	const string Eye = "Camera1st";

	public readonly List<string> Names = new();
	public readonly List<int> Parents = new();
	readonly List<Vector3> bindPositions = new();
	readonly List<Rotation> bindRotations = new();
	readonly Dictionary<string, int> index = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The game's axes to s&amp;box's: its forward (+Y) becomes +X.</summary>
	static readonly Rotation Swap = Rotation.FromYaw( -90 );

	public FirstPersonRig( Nif nif )
	{
		void Visit( int block, int parent, int depth )
		{
			if ( depth > 64 || !Nif.IsNode( nif.TypeOf( block ) ) ) return;
			var o = nif.ReadObject( block, out _, out _ );
			if ( string.IsNullOrEmpty( o.Name ) || index.ContainsKey( o.Name ) ) return;

			int at = Names.Count;
			Names.Add( o.Name );
			Parents.Add( parent );
			bindPositions.Add( o.Local.Translation );
			bindRotations.Add( ToRotation( o.Local.Rotation ) );
			index[o.Name] = at;
			foreach ( int child in o.Children ) Visit( child, at, depth + 1 );
		}
		Visit( 0, -1, 0 );
	}

	public int Find( string name ) => name is not null && index.TryGetValue( name, out var i ) ? i : -1;

	/// <summary>A NIF rotation matrix (columns are the bone's axes) as a rotation.</summary>
	public static Rotation ToRotation( Nif.Matrix3 m ) =>
		Rotation.LookAt( new Vector3( m.M00, m.M10, m.M20 ), new Vector3( m.M02, m.M12, m.M22 ) );

	/// <summary>
	/// Every bone from the eye, in inches and s&amp;box axes: the bind pose when <paramref name="sequence"/> is null,
	/// else the animation at <paramref name="time"/> (bones it doesn't move keep their bind pose). Extra bones, like
	/// a weapon's parts, can be posed by name under <paramref name="extraParents"/>.
	/// </summary>
	public (Vector3 Position, Rotation Rotation)[] Pose( Sequence sequence, float time )
	{
		int count = Names.Count;
		var worldP = new Vector3[count];
		var worldR = new Rotation[count];
		for ( int i = 0; i < count; i++ )
		{
			var (p, r) = Local( i, sequence, time );
			int parent = Parents[i];
			if ( parent < 0 ) { worldP[i] = p; worldR[i] = r; continue; }
			worldP[i] = worldP[parent] + worldR[parent] * p;
			worldR[i] = worldR[parent] * r;
		}

		// Relative to the eye. Only how far the eye turns from its own rest matters, so the axes stay the game's
		int eye = Find( Eye );
		var eyeP = eye >= 0 ? worldP[eye] : Vector3.Zero;
		var eyeTurn = eye >= 0 ? worldR[eye] * EyeBind().Inverse : Rotation.Identity;
		var toView = Swap * eyeTurn.Inverse;

		var pose = new (Vector3, Rotation)[count];
		for ( int i = 0; i < count; i++ )
			pose[i] = (toView * (worldP[i] - eyeP) * GameMount.Scale, toView * worldR[i]);
		return pose;
	}

	Rotation? eyeBind;
	Rotation EyeBind()
	{
		if ( eyeBind is { } known ) return known;
		int eye = Find( Eye );
		var r = Rotation.Identity;
		for ( int i = eye; i >= 0; i = Parents[i] ) r = bindRotations[i] * r;
		eyeBind = r;
		return r;
	}

	/// <summary>A bone's place under its parent: the animation's, where it has one, else the bind pose.</summary>
	(Vector3, Rotation) Local( int bone, Sequence sequence, float time )
	{
		var p = bindPositions[bone];
		var r = bindRotations[bone];
		if ( sequence is not null && sequence.Tracks.TryGetValue( Names[bone], out var track ) )
		{
			var (position, rotation) = track.Sample( time );
			if ( position is { } tp ) p = tp;
			if ( rotation is { } q ) r = new Rotation( q.X, q.Y, q.Z, q.W );
		}
		return (p, r);
	}
}
