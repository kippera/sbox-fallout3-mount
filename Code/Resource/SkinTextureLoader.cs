using Fallout.Formats;

namespace Fallout;

/// <summary>
/// One person's skin: a race's texture (a face, a body, a hand) coloured by the person's FaceGen colour coordinates
/// through the piece's colour morphs (.egt), the way the game makes each face and body its own.
/// </summary>
/// <param name="faceEgt">For a body or hand: the face's colour morphs, whose average shift it takes so it matches the face.</param>
internal sealed class SkinTextureLoader( string texture, string egt, FaceGen.Face face, string faceEgt = null ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		if ( !Host.Exists( texture ) || DdsPixels.Decode( Host.Read( texture ) ) is not { } image )
			throw new InvalidDataException( $"{texture} can't be read for a skin" );
		var tone = faceEgt is not null && faceEgt != egt && Host.Exists( faceEgt ) ? FaceGen.Tone( Host.Read( faceEgt ), face ) : null;
		if ( egt is not null && Host.Exists( egt ) ) FaceGen.Colour( Host.Read( egt ), image.Pixels, image.Width, image.Height, face, tone );
		return Texture.Create( image.Width, image.Height ).WithName( Path ).WithData( image.Pixels ).WithMips().Finish();
	}
}
