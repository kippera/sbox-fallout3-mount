namespace Fallout;

/// <summary>
/// An aid item or ammo box as a spawnable entity (tagged "item" for the spawn menu): the game's model, falling and
/// settling like the game's clutter, and usable as it would be found in the world (<see cref="FalloutItem"/>).
/// </summary>
internal sealed class ItemPrefab( string title, FalloutItem.ItemKind kind, uint record, string model ) : ResourceLoader<GameMount>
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
				if ( loaded.Physics is { Parts.Count: > 0 } )
				{
					go.AddComponent<ModelCollider>().Model = loaded;
					go.AddComponent<Rigidbody>();
				}
				else go.AddComponent<BoxCollider>().Scale = loaded.Bounds.Size.ComponentMax( 4f );
			}

			var item = go.AddComponent<FalloutItem>();
			item.Kind = kind;
			item.Record = record;
			item.Title = title;
		}

		return builder.Create();
	}
}
