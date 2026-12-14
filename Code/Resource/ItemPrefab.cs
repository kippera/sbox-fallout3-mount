namespace Fallout;

/// <summary>
/// An aid item or ammo box as a spawnable entity (tagged "item" for the spawn menu): the game's model, falling and
/// settling like the game's clutter, and usable as it would be found in the world (<see cref="FalloutItem"/>).
/// </summary>
internal sealed class ItemPrefab( string title, FalloutItem.ItemKind kind, uint record, string model, bool convex ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title )
			.WithMetadata( "Group", Host.Title ).WithMetadata( "PreviewModel", model ?? "" );

		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var go = new GameObject( true, title ) { NetworkMode = NetworkMode.Object };

			if ( model is not null && Model.Load( model ) is { IsError: false } loaded )
			{
				go.AddComponent<ModelRenderer>().Model = loaded;
				// Always a body, so it falls and the physics gun can take it: the game's own hulls when the model is one
				// the game simulates, else a box around it (a still model's collision is an exact mesh, which can't move)
				if ( convex && loaded.Physics is { Parts.Count: > 0 } ) go.AddComponent<ModelCollider>().Model = loaded;
				else
				{
					var box = go.AddComponent<BoxCollider>();
					box.Center = loaded.Bounds.Center;
					box.Scale = loaded.Bounds.Size.ComponentMax( 2f );
				}
				go.AddComponent<Rigidbody>();
			}

			var item = go.AddComponent<FalloutItem>();
			item.Kind = kind;
			item.Record = record;
			item.Title = title;
		}

		return builder.Create();
	}
}
