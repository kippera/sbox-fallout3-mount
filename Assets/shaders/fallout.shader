// Fallout 3's lighting shader recreated on top of the standard lighting model:
//   diffuse colour (cut out under the alpha cutoff), times vertex colour where the game uses it
//   tangent-space normal map, whose alpha is the specular mask
//   Blinn-Phong glossiness turned into roughness, only where the mask and the specular colour allow
//   glow map times the emissive colour for self-illumination
//   environment mask making those parts glossier, like the game's cube-map reflections

#include "sbox/pass.slangh"

#include "sbox/common_features.slangh"

Feature( F_BLEND, 0..3, "Blending: opaque, alpha, additive, multiply" );

Mode( Forward );
Mode( Depth, S_MODE_DEPTH );

#ifndef S_ALPHA_TEST
#define S_ALPHA_TEST 1
#endif
#ifndef S_TRANSLUCENT
#define S_TRANSLUCENT 0
#endif

#include "sbox/shared.slangh"

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"
};

#if ( PROGRAM == VFX_PROGRAM_VS )
#include "sbox/vertex.slangh"

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput i = ProcessVertex( v );
	return FinalizeVertex( i );
}
#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
#include "sbox/pixel.slangh"

// How the surface mixes with what's behind it, as the game's alpha property asks:
//   0 solid (with an optional cutout), 1 alpha blended (glass), 2 added on (light beams, glows),
//   3 multiplied in (shadow and grime cards: dark detail on white)
StaticCombo( S_BLEND, F_BLEND, Sys( ALL ) );
#if ( S_BLEND == 1 )
	BoolAttribute( translucent, true );
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, SRC_ALPHA );
	RenderState( DstBlend, INV_SRC_ALPHA );
	RenderState( DepthWriteEnable, false );
#elif ( S_BLEND == 2 )
	BoolAttribute( translucent, true );
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, ONE );
	RenderState( DstBlend, ONE );
	RenderState( DepthWriteEnable, false );
#elif ( S_BLEND == 3 )
	BoolAttribute( translucent, true );
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, DEST_COLOR );
	RenderState( DstBlend, ZERO );
	RenderState( DepthWriteEnable, false );
#else
	BoolAttribute( alphatest, true );
#endif

SamplerState g_sSurface < Filter( Anisotropic ); AddressU( WRAP ); AddressV( WRAP ); >;

CreateInputTexture2D( Color, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1.00, 1.00, 1.00, 1.00 ) );
Texture2D g_tColor < Channel( RGBA, Box( Color ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

CreateInputTexture2D( Normal, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.50, 0.50, 1.00, 0.00 ) );
Texture2D g_tNormal < Channel( RGBA, Box( Normal ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

CreateInputTexture2D( Glow, Srgb, 8, "None", "_glow", ",0/,0/0", Default4( 0.00, 0.00, 0.00, 1.00 ) );
Texture2D g_tGlow < Channel( RGBA, Box( Glow ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

CreateInputTexture2D( EnvMask, Linear, 8, "None", "_mask", ",0/,0/0", Default4( 1.00, 1.00, 1.00, 1.00 ) );
Texture2D g_tEnvMask < Channel( RGBA, Box( EnvMask ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

float g_flAlphaCutoff < Default( 0.0 ); Range( 0.0, 1.0 ); >;
float g_flSpecular < Default( 0.0 ); Range( 0.0, 1.0 ); >;
float g_flGlossiness < Default( 10.0 ); Range( 0.0, 1000.0 ); >;
float3 g_vSpecularColor < Default3( 1.0, 1.0, 1.0 ); >;
float3 g_vEmissive < Default3( 0.0, 0.0, 0.0 ); >;
float g_flEnvironment < Default( 0.0 ); Range( 0.0, 4.0 ); >;
float g_flVertexColors < Default( 0.0 ); Range( 0.0, 1.0 ); >;
float g_flAlpha < Default( 1.0 ); Range( 0.0, 1.0 ); >;
float g_flVertexAlpha < Default( 0.0 ); Range( 0.0, 1.0 ); >;
float g_flUnlit < Default( 0.0 ); Range( 0.0, 1.0 ); >;
float4 g_vFalloff < Default4( 1.0, 0.0, 1.0, 1.0 ); >;
float g_flNormalGreen < Default( 1.0 ); Range( -1.0, 1.0 ); >;

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	float2 uv = i.vTextureCoords.xy;
	float4 texel = g_tColor.Sample( g_sSurface, uv );

	// Opacity as the game works it out: texture alpha times the material's alpha times, if asked, vertex alpha
	texel.a *= g_flAlpha * lerp( 1.0, i.vVertexColor.a, g_flVertexAlpha );

	// Unlit cards fade with the angle they're seen at: start/stop are cosines, with an opacity for each
	if ( g_flUnlit > 0.5 )
	{
		float facing = abs( dot( normalize( i.vNormalWs ), normalize( -i.vPositionWithOffsetWs ) ) );
		float span = g_vFalloff.y - g_vFalloff.x;
		float t = abs( span ) > 0.0001 ? saturate( ( facing - g_vFalloff.x ) / span ) : 0.0;
		texel.a *= lerp( g_vFalloff.z, g_vFalloff.w, t );
	}

	clip( texel.a - g_flAlphaCutoff );

#if ( S_BLEND == 3 )
	// Darken what's behind by the texture, fading back to no change where it's transparent
	float3 tint = texel.rgb * lerp( float3( 1, 1, 1 ), i.vVertexColor.rgb, g_flVertexColors );
	return float4( lerp( float3( 1, 1, 1 ), tint, texel.a ), 1 );
#elif ( S_BLEND == 2 )
	// The game added glows in gamma space, where a 0.3 lift is subtle; the same value added to linear light is about
	// four times brighter. Work it out in gamma space and convert, so stacked glow spheres stay a soft haze.
	float3 gammaColour = pow( max( texel.rgb, 0 ), 1.0 / 2.2 ) * lerp( float3( 1, 1, 1 ), i.vVertexColor.rgb, g_flVertexColors );
	float3 added = pow( saturate( gammaColour * texel.a ), 2.2 );
	return float4( added, 1 );
#endif

	float3 albedo = texel.rgb * lerp( float3( 1, 1, 1 ), i.vVertexColor.rgb, g_flVertexColors );

	// Unlit surfaces show their texture as it is
	if ( g_flUnlit > 0.5 )
	{
#if ( S_BLEND == 1 )
		return float4( albedo, texel.a );
#else
		return float4( albedo, 1 );
#endif
	}

	float4 bump = g_tNormal.Sample( g_sSurface, uv );
	float3 tangentNormal = bump.rgb * 2.0 - 1.0;
	tangentNormal.y *= g_flNormalGreen;
	float3 normal = TransformNormal( normalize( tangentNormal ), i.vNormalWs, i.vTangentUWs, i.vTangentVWs );

	// Blinn-Phong exponent to a roughness of similar highlight size, applied only where the game shone
	float shine = saturate( bump.a * g_flSpecular * max( g_vSpecularColor.r, max( g_vSpecularColor.g, g_vSpecularColor.b ) ) );
	float glossyRoughness = sqrt( sqrt( 2.0 / ( max( g_flGlossiness, 1.0 ) + 2.0 ) ) );
	float roughness = lerp( 1.0, glossyRoughness, shine );

	// Environment-mapped parts reflect their surroundings: make them glossier still
	float reflect = saturate( g_tEnvMask.Sample( g_sSurface, uv ).r * g_flEnvironment );
	roughness = min( roughness, lerp( 1.0, 0.2, reflect ) );

	Material m = Material::Init();
	m.Albedo = albedo;
	m.Normal = normal;
	m.TextureCoords = uv;
	m.Roughness = roughness;
	m.Metalness = reflect * 0.25;
	m.AmbientOcclusion = 1;
	m.TintMask = 1;
#if ( S_BLEND == 1 )
	m.Opacity = texel.a;
#else
	m.Opacity = 1;
#endif
	m.Emission = g_tGlow.Sample( g_sSurface, uv ).rgb * g_vEmissive;
	m.Transmission = 0;

	return ShadingModelStandard::Shade( i, m );
}
#endif
