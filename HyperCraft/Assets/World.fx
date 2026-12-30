#if OPENGL
    #define VS_SHADERMODEL vs_3_0
    #define PS_SHADERMODEL ps_3_0
#else
    #define VS_SHADERMODEL vs_4_0
    #define PS_SHADERMODEL ps_4_0
#endif

float4x4 WorldViewProjection;
float4x4 World;
float4x4 LightViewProjection;
float3 CameraPosition;
float3 SunDirection;
float3 FogColor;
float3 AmbientTint;
float3 SunColor;
float3 SkyHorizonColor;
float3 SkyZenithColor;
float SunIntensity;
float Time;
float WaterMode;
texture BlockAtlas;
texture ShadowMap;
sampler ShadowSampler = sampler_state
{
    Texture = <ShadowMap>;
    MinFilter = Linear;
    MagFilter = Linear;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};
sampler BlockAtlasSampler = sampler_state
{
    Texture = <BlockAtlas>;
    MinFilter = Point;
    MagFilter = Point;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

struct VSInput
{
    float4 Position : POSITION0;
    float4 Color : COLOR0;
    float3 Normal : NORMAL0;
    float2 TexCoord : TEXCOORD0;
};

struct PSInput
{
    float4 Position : POSITION0;
    float4 Color : COLOR0;
    float3 Normal : TEXCOORD0;
    float3 WorldPosition : TEXCOORD1;
    float2 TexCoord : TEXCOORD2;
    float4 LightPosition : TEXCOORD3;
};

PSInput VSMain(VSInput input)
{
    PSInput output;
    float3 position = input.Position.xyz;
    float3 normal = input.Normal;

    if (WaterMode > 0.5)
    {
        float waveA = position.x * 0.19 + Time * 1.15;
        float waveB = position.z * 0.16 - Time * 0.82;
        float crossWave = (position.x + position.z) * 0.105 + Time * 0.72;
        float microWave = position.x * 0.83 + position.z * 0.61 + Time * 1.62;
        position.y += sin(waveA) * 0.16 + cos(waveB) * 0.12
                    + sin(crossWave) * 0.045 + sin(microWave) * 0.025;
        normal = normalize(float3(
            -cos(waveA) * 0.031 - cos(crossWave) * 0.005 - cos(microWave) * 0.021,
            1.0,
            sin(waveB) * 0.022 - cos(crossWave) * 0.005 - cos(microWave) * 0.016));
    }
    else
    {
        // Grass, flowers and reeds lean together in a quiet, layered breeze.
        float plantTile = floor(input.TexCoord.x * 21.0);
        if (plantTile == 10.0 || plantTile == 11.0 || plantTile == 20.0)
        {
            float tipWeight = saturate((0.965 - input.TexCoord.y) / 0.93);
            float breezePhase = Time * 1.08 + position.x * 0.61 + position.z * 0.77;
            float crossBreeze = Time * 0.72 + position.x * 0.19 - position.z * 0.43;
            float sway = sin(breezePhase) * 0.035 + sin(crossBreeze) * 0.018;
            position.x += sway * tipWeight;
            position.z += cos(breezePhase * 0.78) * 0.022 * tipWeight;
        }
    }

    float4 worldPosition = mul(float4(position, 1.0), World);
    output.Position = mul(float4(position, 1.0), WorldViewProjection);
    output.WorldPosition = worldPosition.xyz;
    output.Normal = normalize(mul(normal, (float3x3)World));
    output.Color = input.Color;
    output.TexCoord = input.TexCoord;
    output.LightPosition = mul(float4(position, 1.0), LightViewProjection);
    return output;
}

float3 ToneMap(float3 color)
{
    // ACES fitted curve: protects bright highlights without washing out midtones.
    return saturate((color * (2.51 * color + 0.03)) /
                    (color * (2.43 * color + 0.59) + 0.14));
}

float Hash31(float3 p)
{
    float3 q = frac(p * 0.1031);
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}

float4 PSMain(PSInput input) : COLOR0
{
    float3 normal = normalize(input.Normal);
    float3 viewDirection = normalize(CameraPosition - input.WorldPosition);
    float3 lightDirection = normalize(-SunDirection);
    float nDotL = saturate(dot(normal, lightDirection));

    float hemisphere = saturate(normal.y * 0.5 + 0.5);
    float3 ambient = lerp(float3(0.16, 0.19, 0.23),
                          float3(0.40, 0.48, 0.54), hemisphere) * AmbientTint;
    float3 direct = SunColor * (nDotL * SunIntensity * 1.02);
    float4 materialSample = tex2D(BlockAtlasSampler, input.TexCoord);
    float materialTile = floor(input.TexCoord.x * 21.0);
    if ((input.TexCoord.x > (10.0 / 21.0) && input.TexCoord.x < (12.0 / 21.0)) || input.TexCoord.x > (20.0 / 21.0))
        clip(materialSample.a - 0.42);
    float3 albedo = pow(max(materialSample.rgb * input.Color.rgb, 0.001), 2.2);
    float fineGrain = Hash31(floor(input.WorldPosition * 2.8));
    float broadGrain = Hash31(floor(input.WorldPosition * 0.55));
    float textureVariation = lerp(0.945, 1.055, fineGrain) * lerp(0.98, 1.02, broadGrain);
    albedo *= textureVariation;

    // Fine mottling keeps grass from reading as one continuous flat green sheet.
    if (materialTile == 0.0)
    {
        float grassPatch = Hash31(float3(floor(input.WorldPosition.x), 0.0, floor(input.WorldPosition.z)) * 1.35);
        float bladeFleck = Hash31(float3(floor(input.WorldPosition.x), 0.0, floor(input.WorldPosition.z)) * 5.2);
        albedo *= lerp(float3(0.92, 0.97, 0.87),
                       float3(1.035, 1.045, 0.92), grassPatch);
        albedo += float3(0.008, 0.018, 0.004) * step(0.88, bladeFleck);
    }

    float shadow = 1.0;
    if (WaterMode < 0.5 && input.LightPosition.w > 0.0)
    {
        float3 lightCoord = input.LightPosition.xyz / input.LightPosition.w;
        float2 shadowUv = float2(lightCoord.x * 0.5 + 0.5, -lightCoord.y * 0.5 + 0.5);
        if (shadowUv.x > 0.001 && shadowUv.x < 0.999 &&
            shadowUv.y > 0.001 && shadowUv.y < 0.999 &&
            lightCoord.z > 0.0 && lightCoord.z < 1.0)
        {
            float visibility = 0.0;
            float bias = 0.0042 + (1.0 - nDotL) * 0.0022;
            float2 texel = float2(1.0 / 2048.0, 1.0 / 2048.0);
            for (int sy = -1; sy <= 1; sy++)
            for (int sx = -1; sx <= 1; sx++)
            {
                float storedDepth = tex2D(ShadowSampler, shadowUv + float2(sx, sy) * texel).r;
                visibility += (lightCoord.z - bias <= storedDepth) ? 1.0 : 0.0;
            }
            shadow = lerp(0.64, 1.0, visibility / 9.0);
        }
    }

    float3 lit = albedo * (ambient + direct * shadow);

    // Material-aware highlights: polished stone and snow catch the sun;
    // foliage and soil stay broad and matte.
    float3 halfVector = normalize(lightDirection + viewDirection);
    bool crispMaterial = materialTile == 3.0 || materialTile == 7.0 || materialTile == 8.0;
    float specularPower = crispMaterial ? 52.0 : 18.0;
    float specularStrength = crispMaterial ? 0.15 : 0.018;
    float sunSpecular = pow(saturate(dot(normal, halfVector)), specularPower)
                      * specularStrength * nDotL * shadow;
    lit += sunSpecular * SunColor * SunIntensity;

    // Leaves catch a soft warm rim instead of collapsing into dark green blocks.
    if (materialTile == 6.0 || materialTile == 12.0)
    {
        float leafNoise = Hash31(floor(input.WorldPosition * 3.7));
        float leafBacklight = pow(saturate(dot(-normal, lightDirection)), 1.6);
        float leafTransmission = (0.035 + leafNoise * 0.035)
                               * (0.35 + SunIntensity * 0.65);
        lit += albedo * SunColor * (leafTransmission + leafBacklight * 0.12) * shadow;
        lit *= lerp(0.975, 1.035, leafNoise);
    }

    // Petals use a neutral atlas colour; a world-stable palette gives each plant
    // warm amber, blush, lilac or ivory while leaving the brown centre untouched.
    if (materialTile == 11.0)
    {
        float petalBrightness = max(albedo.r, max(albedo.g, albedo.b));
        float petalMask = smoothstep(0.34, 0.66, petalBrightness);
        float flowerPalette = Hash31(float3(floor(input.WorldPosition.x),
                                             0.0,
                                             floor(input.WorldPosition.z)) * 0.43);
        float3 flowerTint = flowerPalette < 0.24
            ? float3(1.22, 0.70, 0.42)
            : flowerPalette < 0.48
                ? float3(1.10, 0.78, 0.82)
                : flowerPalette < 0.72
                    ? float3(0.78, 0.76, 1.28)
                    : float3(1.06, 1.04, 0.92);
        lit *= lerp(1.0.xxx, flowerTint, petalMask);
    }

    // Warm emissive response for lantern glass in atlas tile 18.
    if (input.TexCoord.x > (18.0 / 21.0) && input.TexCoord.x < (19.0 / 21.0))
        lit += float3(1.45, 0.86, 0.28) * albedo;

    float distanceToCamera = distance(CameraPosition, input.WorldPosition);
    float fog = smoothstep(98.0, 238.0, distanceToCamera);
    float3 fogColorLinear = pow(max(FogColor, 0.001), 2.2);
    float altitudeHaze = saturate((input.WorldPosition.y - 26.0) / 68.0) * 0.13;
    lit = lerp(lit, fogColorLinear, altitudeHaze);

    float alpha = 1.0;
    if (WaterMode > 0.5)
    {
        float fresnel = pow(1.0 - saturate(dot(normal, viewDirection)), 4.0);
        float3 halfVector = normalize(lightDirection + viewDirection);
        float specular = pow(saturate(dot(normal, halfVector)), 96.0);

        float longWave = sin(input.WorldPosition.x * 0.24 + input.WorldPosition.z * 0.72 + Time * 1.45
                              + sin(input.WorldPosition.x * 0.08 - Time * 0.55) * 0.42);
        float crossWave = cos(input.WorldPosition.z * 0.18 - input.WorldPosition.x * 0.62 - Time * 1.05);
        float microRipple = sin(input.WorldPosition.x * 1.37 + input.WorldPosition.z * 0.83 + Time * 1.72)
                          * cos(input.WorldPosition.z * 1.15 - input.WorldPosition.x * 0.42 - Time * 1.08);
        float ripple = longWave * 0.62 + crossWave * 0.18 + microRipple * 0.20;
        float shimmer = smoothstep(0.68, 0.97, ripple) * 0.13
                      + smoothstep(0.86, 0.99, microRipple) * 0.035;

        float3 deepWater = lerp(float3(0.004, 0.014, 0.045), float3(0.008, 0.062, 0.12), saturate(SunIntensity));
        float3 shallowWater = lerp(float3(0.014, 0.055, 0.12), float3(0.018, 0.22, 0.33), saturate(SunIntensity));
        float3 waterBody = lerp(deepWater, shallowWater, saturate(nDotL * 0.62 + 0.22));

        // Water reflects the current sky palette, so twilight and moonlight reach the lake.
        float3 reflectionDirection = reflect(-viewDirection, normal);
        float reflectionHeight = saturate(reflectionDirection.y * 0.5 + 0.5);
        float3 skyHorizonLinear = pow(max(SkyHorizonColor, 0.001), 2.2);
        float3 skyZenithLinear = pow(max(SkyZenithColor, 0.001), 2.2);
        float3 reflectedSky = lerp(skyHorizonLinear, skyZenithLinear,
                                  smoothstep(0.22, 0.94, reflectionHeight));

        float reflectionMask = saturate(fresnel * 2.0 + 0.18);
        float reflectionDistortion = ripple * 0.017 + microRipple * 0.006;
        reflectedSky += reflectionDistortion.xxx;
        lit = lerp(waterBody, reflectedSky, reflectionMask * 0.66);

        float deepFade = saturate((input.WorldPosition.y - 6.0) / 7.0);
        lit = lerp(lit * 0.72, lit, deepFade);

        // Vertex red encodes distance to the bank. Foam stays narrow and broken.
        float shoreDistance = saturate(input.Color.r);
        float foamThreshold = smoothstep(0.78, 0.99, shoreDistance);
        float foamPattern = 0.55 + 0.45 * sin(
            input.WorldPosition.x * 2.8 + input.WorldPosition.z * 1.9 + Time * 1.35);
        float shoreFoam = foamThreshold * saturate(foamPattern);
        float3 foamColor = lerp(float3(0.43, 0.62, 0.72),
                                float3(0.96, 0.78, 0.64), saturate(SunIntensity));
        lit = lerp(lit, foamColor, shoreFoam * 0.18);

        float3 waterHighlight = lerp(float3(0.28, 0.39, 0.72), SunColor, saturate(SunIntensity));
        float sunGlint = pow(saturate(dot(reflect(-viewDirection, normal), lightDirection)), 44.0);
        float brokenGlint = sunGlint * (0.35 + smoothstep(0.58, 0.96, microRipple) * 0.65);
        lit += (specular * 0.95 + shimmer + brokenGlint * 0.24) * waterHighlight;
        alpha = 0.96;
    }
    else
    {
        float backlight = pow(saturate(dot(-normal, lightDirection)), 2.0) * 0.05;
        lit += albedo * backlight;
    }

    lit = lerp(lit, fogColorLinear, fog * 0.78);
    float luminance = dot(lit, float3(0.2126, 0.7152, 0.0722));
    lit = lerp(luminance.xxx, lit, 0.94);
    float3 mapped = ToneMap(lit * 1.06);
    float3 gammaCorrected = pow(max(mapped, 0.001), 1.0 / 2.2);
    return float4(gammaCorrected, alpha);
}

struct ShadowPSInput
{
    float4 Position : POSITION0;
    float Depth : TEXCOORD0;
    float2 TexCoord : TEXCOORD1;
};

ShadowPSInput ShadowVS(VSInput input)
{
    ShadowPSInput output;
    float4 clipPosition = mul(float4(input.Position.xyz, 1.0), LightViewProjection);
    output.Position = clipPosition;
    output.Depth = clipPosition.z / max(clipPosition.w, 0.0001);
    output.TexCoord = input.TexCoord;
    return output;
}

float4 ShadowPS(ShadowPSInput input) : COLOR0
{
    float4 material = tex2D(BlockAtlasSampler, input.TexCoord);
    if ((input.TexCoord.x > (10.0 / 21.0) && input.TexCoord.x < (12.0 / 21.0)) || input.TexCoord.x > (20.0 / 21.0))
        clip(material.a - 0.42);
    return saturate(input.Depth).xxxx;
}

technique ShadowDepth
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL ShadowVS();
        PixelShader = compile PS_SHADERMODEL ShadowPS();
    }
}

technique HyperCraft
{
    pass P0
    {
        VertexShader = compile VS_SHADERMODEL VSMain();
        PixelShader = compile PS_SHADERMODEL PSMain();
    }
}
