// Fallout 3's landscape: a base texture with up to six layers painted over it, each layer blended over everything
// before it by its own per-vertex opacity, the way the game draws a quadrant's texture passes one after another.
//   colour and normal maps blended in order (normal maps blended before decoding, so a flat stand-in never
//   dilutes a real one), times the vertex colours the game bakes into the land
//   matte, with a little shine where the normal maps' alpha (their specular mask) says so

#include "sbox/pass.slangh"

#include "sbox/common_features.slangh"

Mode( Forward );
Mode( Depth, S_MODE_DEPTH );

#define S_ALPHA_TEST 0
#define S_TRANSLUCENT 0

#include "sbox/shared.slangh"

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
	// The land's own vertex colour: the engine's vVertexColor is the per-instance tint, not this
	float4 vMeshColor : COLOR0 < Semantic( Color ); >;
	// Layer opacities: layers 1-4, then 5-6 (slot 0 is the base, always fully there)
	float4 vLandW0 : TEXCOORD4 < Semantic( None ); >;
	float4 vLandW1 : TEXCOORD5 < Semantic( None ); >;
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"
	float4 vLandColor : TEXCOORD8;
	float4 vLandW0 : TEXCOORD9;
	float4 vLandW1 : TEXCOORD10;
};

#if ( PROGRAM == VFX_PROGRAM_VS )
#include "sbox/vertex.slangh"

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput i = ProcessVertex( v );
	i.vLandColor = v.vMeshColor;
	i.vLandW0 = v.vLandW0;
	i.vLandW1 = v.vLandW1;
	return FinalizeVertex( i );
}
#endif

#if ( PROGRAM == VFX_PROGRAM_PS )

#include "sbox/pixel.slangh"

SamplerState g_sLand < Filter( Anisotropic ); AddressU( WRAP ); AddressV( WRAP ); >;

CreateInputTexture2D( Layer0, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1.00, 1.00, 1.00, 1.00 ) );
CreateInputTexture2D( Layer1, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1.00, 1.00, 1.00, 1.00 ) );
CreateInputTexture2D( Layer2, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1.00, 1.00, 1.00, 1.00 ) );
CreateInputTexture2D( Layer3, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1.00, 1.00, 1.00, 1.00 ) );
CreateInputTexture2D( Layer4, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1.00, 1.00, 1.00, 1.00 ) );
CreateInputTexture2D( Layer5, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1.00, 1.00, 1.00, 1.00 ) );
CreateInputTexture2D( Layer6, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1.00, 1.00, 1.00, 1.00 ) );
Texture2D g_tLayer0 < Channel( RGBA, Box( Layer0 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tLayer1 < Channel( RGBA, Box( Layer1 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tLayer2 < Channel( RGBA, Box( Layer2 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tLayer3 < Channel( RGBA, Box( Layer3 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tLayer4 < Channel( RGBA, Box( Layer4 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tLayer5 < Channel( RGBA, Box( Layer5 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tLayer6 < Channel( RGBA, Box( Layer6 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

CreateInputTexture2D( Normal0, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.50, 0.50, 1.00, 0.00 ) );
CreateInputTexture2D( Normal1, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.50, 0.50, 1.00, 0.00 ) );
CreateInputTexture2D( Normal2, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.50, 0.50, 1.00, 0.00 ) );
CreateInputTexture2D( Normal3, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.50, 0.50, 1.00, 0.00 ) );
CreateInputTexture2D( Normal4, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.50, 0.50, 1.00, 0.00 ) );
CreateInputTexture2D( Normal5, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.50, 0.50, 1.00, 0.00 ) );
CreateInputTexture2D( Normal6, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.50, 0.50, 1.00, 0.00 ) );
Texture2D g_tNormal0 < Channel( RGBA, Box( Normal0 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tNormal1 < Channel( RGBA, Box( Normal1 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tNormal2 < Channel( RGBA, Box( Normal2 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tNormal3 < Channel( RGBA, Box( Normal3 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tNormal4 < Channel( RGBA, Box( Normal4 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tNormal5 < Channel( RGBA, Box( Normal5 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tNormal6 < Channel( RGBA, Box( Normal6 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

// How many slots hold a texture: the base plus the quadrant's layers (1..7)
float g_flLayerCount < Default( 1.0 ); Range( 1.0, 7.0 ); >;
float g_flTiling < Default( 1.0 ); Range( 0.0, 64.0 ); >;
float g_flNormalGreen < Default( 1.0 ); Range( -1.0, 1.0 ); >;

// One layer over what's below it. Layers past the quadrant's count hold stand-ins and are left out entirely; that test
// is the same for the whole draw, so the samples stay in uniform control flow and keep their mip derivatives.
void BlendLayer( Texture2D colour, Texture2D bump, float2 uv, float weight, float slot, inout float4 albedo, inout float4 normal )
{
	if ( slot >= g_flLayerCount ) return;
	albedo = lerp( albedo, colour.Sample( g_sLand, uv ), weight );
	normal = lerp( normal, bump.Sample( g_sLand, uv ), weight );
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	float2 uv = i.vTextureCoords.xy * g_flTiling;
	float4 w0 = saturate( i.vLandW0 );
	float4 w1 = saturate( i.vLandW1 );

	float4 albedo = g_tLayer0.Sample( g_sLand, uv );
	float4 bump = g_tNormal0.Sample( g_sLand, uv );
	BlendLayer( g_tLayer1, g_tNormal1, uv, w0.x, 1.0, albedo, bump );
	BlendLayer( g_tLayer2, g_tNormal2, uv, w0.y, 2.0, albedo, bump );
	BlendLayer( g_tLayer3, g_tNormal3, uv, w0.z, 3.0, albedo, bump );
	BlendLayer( g_tLayer4, g_tNormal4, uv, w0.w, 4.0, albedo, bump );
	BlendLayer( g_tLayer5, g_tNormal5, uv, w1.x, 5.0, albedo, bump );
	BlendLayer( g_tLayer6, g_tNormal6, uv, w1.y, 6.0, albedo, bump );

	// Vertex colours are stored in gamma. Times the per-instance tint once, so ModelRenderer.Tint still works.
	float3 colour = albedo.rgb * SrgbGammaToLinear( i.vLandColor.rgb ) * i.vVertexColor.rgb;

	float3 tangentNormal = bump.rgb * 2.0 - 1.0;
	tangentNormal.y *= g_flNormalGreen;
	float3 normal = TransformNormal( normalize( tangentNormal ), i.vNormalWs, i.vTangentUWs, i.vTangentVWs );

	Material m = Material::Init();
	m.Albedo = colour;
	m.Normal = normal;
	m.TextureCoords = uv;
	// Land is mostly matte (LTEX specular exponent 30); the normal maps' alpha marks the odd wet or rocky shine
	m.Roughness = lerp( 1.0, 0.6, saturate( bump.a ) * 0.5 );
	m.Metalness = 0;
	m.AmbientOcclusion = 1;
	m.TintMask = 1;
	m.Opacity = 1;
	m.Emission = 0;
	m.Transmission = 0;

	return ShadingModelStandard::Shade( i, m );
}
#endif
