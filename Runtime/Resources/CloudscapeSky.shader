// Céu procedural do Cloudscape URP:
// - Espalhamento atmosférico físico (Rayleigh + Mie, crepúsculo civil/náutico/astronômico, Cinturão de Vênus).
// - Sol realista com escurecimento de bordo (limb darkening), coroa e avermelhamento/achatamento no horizonte.
// - Lua 3D ray-traced travada por maré com mares lunares, crateras em relevo no terminador (Lommel-Seeliger),
//   fase física determinada pela direção real do Sol, luz cinérea (earthshine), ocultação de estrelas e mistura diurna.
// - Estrelas espectrais com cintilação atmosférica, Via Láctea sutil e nuvens iluminadas pelo Sol e pela Lua.
Shader "Cloudscape/Procedural Sky"
{
    Properties
    {
        _Zenith("Céu no alto", Color) = (0.18, 0.38, 0.78, 1)
        _Horizon("Céu no horizonte", Color) = (0.68, 0.8, 0.93, 1)
        _Ground("Abaixo do horizonte", Color) = (0.36, 0.38, 0.36, 1)
        _SunColor("Sol", Color) = (1, 0.93, 0.8, 1)
        _SunSize("Tamanho do sol", Range(0.0005, 0.01)) = 0.0018
        _Cover("Cobertura de nuvens", Range(0, 1)) = 0.48
        _Softness("Maciez das bordas", Range(0.02, 0.5)) = 0.22
        _Wind("Vento (x, z) e mudança de forma (w)", Vector) = (0.012, 0.006, 0, 0.004)
        _Scale("Tamanho das nuvens", Float) = 1.6
        _CloudLight("Nuvem iluminada", Color) = (1, 0.98, 0.95, 1)
        _CloudShade("Nuvem na sombra", Color) = (0.55, 0.6, 0.7, 1)
        _Exposure("Exposição", Range(0.2, 3)) = 1.15
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off
        Pass
        {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Zenith, _Horizon, _Ground, _SunColor, _CloudLight, _CloudShade;
                float _SunSize, _Cover, _Softness, _Scale, _Exposure;
                float4 _Wind;
            CBUFFER_END

            float4 _CloudscapeSkyState;   // x=warmth, y=overcast, z=night, w=morning
            float4 _CloudscapeCelestial;  // direção da luz principal ativa (retrocompatibilidade)
            float4 _CloudscapeWind;       // xy=dir, zw=travel
            float4 _CloudscapeSunDir;     // xyz=sunDir, w=sunAngularRadius
            float4 _CloudscapeMoonDir;    // xyz=moonDir, w=moonPhase
            float4 _CloudscapeMoonRight;  // xyz=moonRight, w=moonAngularRadius
            float4 _CloudscapeMoonUp;     // xyz=moonUp, w=earthshine
            float4 _CloudscapeSunTint;    // rgb=sunTransmittance, w=siderealAngleRad
            float4 _CloudscapeMoonTint;   // rgb=moonTransmittance, w=deepNight
            float _CloudscapeNubisSky;    // 1 = nuvens volumétricas desenhadas por cima (VolumetricCloudRenderer); as nuvens 2D saem

            struct A { float4 p : POSITION; };
            struct V { float4 h : SV_POSITION; float3 d : TEXCOORD0; };

            V vert(A i)
            {
                V o;
                o.h = TransformObjectToHClip(i.p.xyz);
                o.d = i.p.xyz;
                return o;
            }

            float hash(float3 p)
            {
                p = frac(p * 0.3183099 + 0.1);
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }

            float2 hash2(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.xx + p3.yz) * p3.zy);
            }

            float noise(float3 x)
            {
                float3 i = floor(x), f = frac(x);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(lerp(hash(i), hash(i + float3(1,0,0)), f.x), lerp(hash(i + float3(0,1,0)), hash(i + float3(1,1,0)), f.x), f.y),
                            lerp(lerp(hash(i + float3(0,0,1)), hash(i + float3(1,0,1)), f.x), lerp(hash(i + float3(0,1,1)), hash(i + float3(1,1,1)), f.x), f.y), f.z);
            }

            float fbm(float3 p)
            {
                float v = 0.0, a = 0.5;
                [unroll] for (int k = 0; k < 5; k++)
                {
                    v += a * noise(p);
                    p = p * 2.03 + float3(1.7, 9.2, 4.1);
                    a *= 0.5;
                }
                return v;
            }

            float fbm3(float3 p)
            {
                float v = 0.0, a = 0.5;
                [unroll] for (int k = 0; k < 3; k++)
                {
                    v += a * noise(p);
                    p = p * 2.11 + float3(3.1, 7.4, 2.9);
                    a *= 0.5;
                }
                return v;
            }

            // Função de fase de Mie (Henyey-Greenstein) para auréola solar/lunar realista.
            float MiePhase(float cosTheta, float g)
            {
                float g2 = g * g;
                float denom = max(0.001, 1.0 + g2 - 2.0 * g * cosTheta);
                return (1.0 - g2) / (4.0 * 3.14159265 * pow(denom, 1.5));
            }

            // Camada de crateras lunares em espaço tangente da esfera (escorço 3D automático perto das bordas).
            float CraterLayer(float2 p, float scale, float seedOffset)
            {
                float2 gp = p * scale;
                float2 cell = floor(gp);
                float2 f = frac(gp);
                float height = 0.0;
                [unroll] for (int dy = -1; dy <= 1; dy++)
                [unroll] for (int dx = -1; dx <= 1; dx++)
                {
                    float2 neighbor = float2(dx, dy);
                    float2 id = cell + neighbor;
                    float2 rnd = hash2(id + seedOffset);
                    float2 center = neighbor + 0.18 + 0.64 * rnd;
                    float dist = length(f - center);
                    float radius = lerp(0.16, 0.44, hash(float3(id, seedOffset)));
                    float q = dist / radius;
                    if (q < 1.25)
                    {
                        // Bacia côncava + anel elevado na borda da cratera.
                        float bowl = smoothstep(0.0, 0.88, q) - 1.0;
                        float rim = exp(-pow((q - 0.90) / 0.15, 2.0)) * 0.42;
                        float peak = exp(-pow(q / 0.16, 2.0)) * 0.16 * step(0.32, radius);
                        height += (bowl * 0.68 + rim + peak) * step(0.38, rnd.x);
                    }
                }
                return height;
            }

            // Avalia altura e albedo da superfície lunar fixa (mares basálticos, terras altas e crateras).
            void SampleLunarSurface(float3 nLocal, out float albedo, out float height)
            {
                float2 p = nLocal.xy;
                // Mares lunares clássicos (bacias escuras orgânicas distorcidas por fbm).
                float warp = (fbm3(nLocal * 3.4 + float3(2.1, -1.7, 4.3)) - 0.5) * 0.34;
                float2 mp = p + warp;
                float mareImbrium = exp(-dot(mp - float2(-0.24, 0.30), mp - float2(-0.24, 0.30)) * 5.8);
                float oceanus = exp(-dot((mp - float2(-0.46, 0.02)) * float2(1.1, 0.65), (mp - float2(-0.46, 0.02)) * float2(1.1, 0.65)) * 4.5);
                float mareSerenitatis = exp(-dot(mp - float2(0.18, 0.28), mp - float2(0.18, 0.28)) * 9.5);
                float mareTranquil = exp(-dot(mp - float2(0.30, 0.05), mp - float2(0.30, 0.05)) * 8.2);
                float mareFecund = exp(-dot(mp - float2(0.46, -0.14), mp - float2(0.46, -0.14)) * 12.0);
                float mareNubium = exp(-dot(mp - float2(-0.18, -0.26), mp - float2(-0.18, -0.26)) * 10.0);
                float mareCrisium = exp(-dot(mp - float2(0.64, 0.22), mp - float2(0.64, 0.22)) * 34.0);
                float mareField = saturate(mareImbrium * 0.95 + oceanus * 0.82 + mareSerenitatis * 0.90 +
                                           mareTranquil * 0.88 + mareFecund * 0.72 + mareNubium * 0.65 + mareCrisium * 0.95);
                float detailNoise = fbm3(nLocal * 9.5 + float3(-3.2, 5.1, 1.8));
                float microNoise = noise(nLocal * 28.0);
                float maria = smoothstep(0.28, 0.72, mareField + (detailNoise - 0.5) * 0.35);

                // Crateras em duas escalas (mais densas nas terras altas, mais suaves nos mares).
                float cBig = CraterLayer(p, 4.2, 11.7);
                float cSmall = CraterLayer(p, 11.5, 47.3) * 0.45;
                float highlands = 1.0 - maria * 0.62;
                height = (cBig * 0.72 + cSmall * 0.55) * highlands + (detailNoise - 0.5) * 0.24 + (microNoise - 0.5) * 0.08;

                // Sistema de raios brilhantes de uma cratera jovem (estilo Tycho no hemisfério sul).
                float2 tychoDelta = p - float2(-0.14, -0.58);
                float tychoDist = length(tychoDelta);
                float tychoAng = atan2(tychoDelta.y, tychoDelta.x);
                float tychoRays = pow(0.5 + 0.5 * cos(tychoAng * 11.0 + detailNoise * 2.2), 6.0)
                                * smoothstep(0.55, 0.04, tychoDist) * smoothstep(0.015, 0.05, tychoDist);
                float tychoRim = exp(-pow((tychoDist - 0.045) / 0.018, 2.0));

                float baseRegolith = lerp(0.84, 0.39, maria);
                albedo = saturate(baseRegolith + (detailNoise - 0.5) * 0.16 + (microNoise - 0.5) * 0.08 +
                                  max(0.0, cBig) * 0.16 + tychoRays * 0.22 + tychoRim * 0.18);
            }

            // Densidade das nuvens num ponto do "teto" de nuvens.
            float cloud(float2 uv, float t)
            {
                float3 p = float3(uv * _Scale - _CloudscapeWind.zw * 0.006 + _Wind.xy * t * 0.15, t * _Wind.w);
                float base = fbm(p);
                float detail = fbm(p * 3.1 + 5.3);
                float d = base * 0.8 + detail * 0.25;
                float threshold = 1.0 - _Cover - _CloudscapeSkyState.y * 0.27;
                return smoothstep(threshold, threshold + _Softness, d);
            }

            // Rotação sideral de uma direção em torno do polo celeste.
            float3 RotateSidereal(float3 dir, float angle)
            {
                // Eixo polar consistente com latitude -23.5° e azimute norte da cena (39°).
                float3 axis = normalize(float3(0.577, -0.399, 0.713));
                float s, c;
                sincos(angle, s, c);
                return dir * c + cross(axis, dir) * s + axis * dot(axis, dir) * (1.0 - c);
            }

            half4 frag(V i) : SV_Target
            {
                float3 d = normalize(i.d);
                float pixelAng = max(length(fwidth(d)), 0.0004);
                Light mainL = GetMainLight();
                float t = _Time.y;

                bool hasModel = dot(_CloudscapeSunDir.xyz, _CloudscapeSunDir.xyz) > 0.1;
                float3 sunDir = hasModel ? normalize(_CloudscapeSunDir.xyz) : (dot(_CloudscapeCelestial.xyz, _CloudscapeCelestial.xyz) > 0.1 ? normalize(_CloudscapeCelestial.xyz) : SafeNormalize(mainL.direction));
                float sunAngRad = hasModel && _CloudscapeSunDir.w > 0.001 ? _CloudscapeSunDir.w : max(0.011, sqrt(_SunSize) * 0.30);

                bool hasMoon = dot(_CloudscapeMoonDir.xyz, _CloudscapeMoonDir.xyz) > 0.1;
                float3 moonDir = hasMoon ? normalize(_CloudscapeMoonDir.xyz) : -sunDir;
                float moonPhase = hasMoon ? _CloudscapeMoonDir.w : 0.92;
                float moonAngRad = hasMoon && _CloudscapeMoonRight.w > 0.001 ? _CloudscapeMoonRight.w : 0.0205;
                float3 moonUp = hasMoon && dot(_CloudscapeMoonUp.xyz, _CloudscapeMoonUp.xyz) > 0.1
                    ? normalize(_CloudscapeMoonUp.xyz)
                    : normalize(abs(moonDir.y) < 0.95 ? cross(cross(moonDir, float3(0,1,0)), moonDir) : float3(0,0,1));
                float3 moonRight = hasMoon && dot(_CloudscapeMoonRight.xyz, _CloudscapeMoonRight.xyz) > 0.1
                    ? normalize(_CloudscapeMoonRight.xyz)
                    : normalize(cross(moonUp, moonDir));
                float earthshine = hasMoon ? _CloudscapeMoonUp.w : 0.03;

                half3 sunTint = hasModel && dot(_CloudscapeSunTint.rgb, _CloudscapeSunTint.rgb) > 0.01 ? (half3)_CloudscapeSunTint.rgb : _SunColor.rgb;
                half3 moonTint = hasMoon && dot(_CloudscapeMoonTint.rgb, _CloudscapeMoonTint.rgb) > 0.01 ? (half3)_CloudscapeMoonTint.rgb : half3(0.86, 0.90, 0.96);
                float sidereal = hasModel ? _CloudscapeSunTint.w : 0.0;

                half warmth = _CloudscapeSkyState.x;
                half overcast = _CloudscapeSkyState.y;
                half night = _CloudscapeSkyState.z;
                half deepNight = hasMoon ? (half)_CloudscapeMoonTint.w : night;

                // ---------- 1. Atmosfera física (Rayleigh + crepúsculo + Cinturão de Vênus) ----------
                float up = saturate(d.y);
                float viewAir = 1.0 / (up + 0.115); // massa de ar relativa ao olhar perto do horizonte
                float sunAlt = sunDir.y;
                float twilightBand = smoothstep(-0.28, -0.02, sunAlt) * (1.0 - smoothstep(0.02, 0.34, sunAlt));
                float civilGlow = smoothstep(-0.24, 0.06, sunAlt);

                half3 sunsetCol = lerp(half3(1.55, 0.34, 0.07), half3(1.38, 0.56, 0.28), _CloudscapeSkyState.w);
                half3 blueHourHoriz = half3(0.11, 0.16, 0.30);
                half3 nightHoriz = half3(0.032, 0.048, 0.095);
                half3 nightZenith = half3(0.002, 0.005, 0.018);

                half3 horizon = lerp(_Horizon.rgb, sunsetCol * 0.76 + half3(0.18, 0.12, 0.14), warmth * 0.85);
                horizon = lerp(horizon, blueHourHoriz, smoothstep(0.25, 0.85, night) * (1.0 - deepNight * 0.72));
                horizon = lerp(horizon, nightHoriz, deepNight);

                half3 zenith = lerp(_Zenith.rgb, half3(0.075, 0.125, 0.30), warmth * 0.85);
                zenith = lerp(zenith, nightZenith, night);

                half3 sky = lerp(horizon, zenith, pow(up, lerp(0.54, 0.42, warmth)));

                // Faixa solar no horizonte (dispersão de Rayleigh direcional durante amanhecer/pôr do sol/crepúsculo).
                float toSun = dot(d, sunDir);
                float sunAzAlign = saturate(dot(normalize(float3(d.x, 0.0, d.z) + 1e-5), normalize(float3(sunDir.x, 0.0, sunDir.z) + 1e-5)));
                float horizonBelt = exp(-up * 7.5);
                sky += sunsetCol * pow(sunAzAlign, 2.4) * horizonBelt * twilightBand * 0.68 * (1.0 - overcast * 0.75);

                // Cinturão de Vênus (faixa rosada anti-solar) e Sombra da Terra (faixa azul-escura abaixo dela).
                float antiSunAlign = saturate(-dot(normalize(float3(d.x, 0.0, d.z) + 1e-5), normalize(float3(sunDir.x, 0.0, sunDir.z) + 1e-5)));
                float earthShadow = smoothstep(0.11, 0.0, up) * antiSunAlign * twilightBand;
                float venusBelt = exp(-pow((up - 0.11) / 0.085, 2.0)) * antiSunAlign * twilightBand;
                sky = lerp(sky, half3(0.07, 0.095, 0.185), earthShadow * 0.58 * (1.0 - overcast * 0.8));
                sky += half3(0.46, 0.21, 0.26) * venusBelt * 0.52 * (1.0 - overcast * 0.82);

                // Espalhamento de Mie ao redor do Sol (auréola atmosférica realista).
                float mieWide = MiePhase(toSun, 0.72);
                float mieTight = MiePhase(toSun, 0.935);
                float sunAtmoVis = smoothstep(-0.14, 0.08, sunAlt) * (1.0 - overcast * 0.82);
                half3 mieColor = lerp(sunTint, sunsetCol, warmth * 0.6);
                sky += mieColor * (mieWide * 0.24 + mieTight * 0.045) * sunAtmoVis;

                // Auréola de luar (espalhamento atmosférico noturno suave em volta da Lua).
                float toMoon = dot(d, moonDir);
                float moonVisAbove = smoothstep(-0.04, 0.06, moonDir.y);
                float moonMie = MiePhase(toMoon, 0.76) * 0.12 + MiePhase(toMoon, 0.94) * 0.022;
                half3 moonGlowTint = lerp(half3(0.55, 0.68, 0.92), moonTint, 0.55);
                sky += moonGlowTint * moonMie * (0.15 + 0.85 * moonPhase) * moonVisAbove * (0.25 + 0.75 * night) * (1.0 - overcast * 0.55);

                // Nebulosidade geral fecha e acinzenta a abóbada.
                sky = lerp(sky, lerp(half3(0.28, 0.33, 0.40), half3(0.018, 0.028, 0.052), night), overcast * 0.76);
                if (d.y < 0.0)
                    sky = lerp(horizon, _Ground.rgb * (1.0 - 0.88 * night), saturate(-d.y * 6.0));

                // ---------- 2. Espaço profundo: Estrelas espectrais + Via Láctea (ocultadas atrás da Lua) ----------
                float moonOccult = 0.0;
                half3 moonContrib = 0.0;
                if (d.y > -0.025 && toMoon > 0.985)
                {
                    float3 perpM = d - moonDir * toMoon;
                    float2 discUV = float2(dot(perpM, moonRight), dot(perpM, moonUp)) / max(0.001, moonAngRad);
                    float r2 = dot(discUV, discUV);
                    if (r2 < 1.12)
                    {
                        float r = sqrt(max(r2, 0.0));
                        float aa = clamp(pixelAng / max(0.001, moonAngRad) * 1.15, 0.015, 0.08);
                        float discMask = 1.0 - smoothstep(1.0 - aa, 1.0 + aa, r);
                        float horizonClip = smoothstep(-0.015, 0.015, d.y);
                        moonOccult = discMask * horizonClip;

                        // Esfera 3D exata + gradiente de relevo das crateras.
                        float2 uv = r > 1.0 ? discUV / r : discUV;
                        float zFront = sqrt(saturate(1.0 - dot(uv, uv)));
                        float3 nLocal = float3(uv.x, uv.y, zFront);

                        float albedo, h0, hx, hy, dummy;
                        SampleLunarSurface(nLocal, albedo, h0);
                        const float eps = 0.014;
                        float3 nX = normalize(float3(uv.x + eps, uv.y, sqrt(saturate(1.0 - dot(uv + float2(eps, 0.0), uv + float2(eps, 0.0))))));
                        float3 nY = normalize(float3(uv.x, uv.y + eps, sqrt(saturate(1.0 - dot(uv + float2(0.0, eps), uv + float2(0.0, eps))))));
                        SampleLunarSurface(nX, dummy, hx);
                        SampleLunarSurface(nY, dummy, hy);

                        float bumpStrength = 0.62;
                        float3 nSphereWorld = normalize(moonRight * nLocal.x + moonUp * nLocal.y - moonDir * nLocal.z);
                        float3 nBumpedWorld = normalize(nSphereWorld - moonRight * ((hx - h0) / eps * bumpStrength) - moonUp * ((hy - h0) / eps * bumpStrength));

                        // Iluminação solar real na esfera lunar: Lommel-Seeliger (regolito áspero) + sombra no terminador.
                        float globalSun = dot(nSphereWorld, sunDir);
                        float terminator = smoothstep(-0.05, 0.09, globalSun);
                        float mu0 = saturate(dot(nBumpedWorld, sunDir));
                        float mu = saturate(nLocal.z);
                        float lommel = (mu0 / max(0.09, mu0 + mu * 0.68)) * 1.48;
                        // Leve realce perto da oposição lunar e micro-sombreamento no terminador.
                        float lit = lommel * terminator;

                        // Luz cinérea (earthshine) na face escura, visível sobretudo à noite.
                        half3 earthshineCol = half3(0.42, 0.56, 0.80) * (earthshine * (0.20 + 0.80 * deepNight) * (1.0 - terminator));

                        // Cor do regolito lunar iluminado + atenuação atmosférica quando baixa perto do horizonte.
                        half3 regolithColor = half3(0.96, 0.94, 0.90) * albedo;
                        float limbFade = lerp(0.84, 1.0, pow(mu, 0.35));
                        // Intensidade realista: sutil no céu azul diurno (como na vida real), nítida no crepúsculo e brilhante à noite.
                        float moonExposure = lerp(0.58, 2.35, smoothstep(0.0, 0.95, night));
                        half3 moonRadiance = regolithColor * (lit * moonExposure * limbFade + earthshineCol);
                        moonRadiance *= moonTint;
                        moonContrib = moonRadiance * moonOccult * (1.0 - overcast * 0.94);
                    }
                }

                // Estrelas e Via Láctea (somente acima do horizonte, fora da Lua, e esmaecidas no crepúsculo/luar).
                float starVis = smoothstep(0.18, 0.92, night) * (1.0 - overcast * 0.95) * (1.0 - moonOccult);
                if (starVis > 0.005 && d.y > 0.0)
                {
                    float3 sd = RotateSidereal(d, sidereal);
                    float horizonAtten = smoothstep(0.015, 0.26, d.y);
                    // Ofuscamento próximo à Lua brilhante (como o olho/câmera real).
                    float moonGlareMask = 1.0 - smoothstep(0.92, 0.999, toMoon) * moonPhase * 0.82 * moonVisAbove;

                    // Camada 1: estrelas mais brilhantes com cores espectrais (O/B azul, G branco-amarelo, K/M âmbar).
                    float3 g1 = sd * 155.0;
                    float3 c1 = floor(g1);
                    float s1 = hash(c1);
                    float3 off1 = float3(hash(c1 + 3.1), hash(c1 + 7.7), hash(c1 + 13.3)) * 0.55 + 0.225;
                    float dist1 = length(frac(g1) - off1);
                    float bright1 = (1.0 - smoothstep(0.03, 0.22, dist1)) * step(0.976, s1);
                    float twinkleFreq = 2.4 + hash(c1 + 19.1) * 5.2;
                    // Cintilação atmosférica real: quase nula no zênite, forte perto do horizonte!
                    float twinkleAmp = lerp(0.08, 0.55, pow(1.0 - up, 2.0));
                    float twinkle = 1.0 - twinkleAmp * (0.5 + 0.5 * sin(t * twinkleFreq + s1 * 62.8));
                    float temp = hash(c1 + 29.7);
                    half3 starColor = temp < 0.32 ? half3(0.76, 0.87, 1.0)
                                    : temp < 0.72 ? half3(1.0, 0.98, 0.94)
                                    : half3(1.0, 0.82, 0.62);

                    // Camada 2: campo fino de estrelas fracas (só aparece em noite profunda).
                    float3 g2 = sd * 310.0;
                    float3 c2 = floor(g2);
                    float s2 = hash(c2 + 51.3);
                    float bright2 = (1.0 - smoothstep(0.04, 0.26, length(frac(g2) - 0.5))) * step(0.980, s2) * deepNight * 0.48;

                    // Faixa sutil da Via Láctea inclinada no céu noturno limpo.
                    float3 galNormal = normalize(float3(0.46, 0.42, -0.78));
                    float galPlane = exp(-pow(dot(sd, galNormal) * 4.8, 2.0));
                    float galClump = fbm3(sd * 5.5 + float3(1.2, 4.7, -2.3));
                    float galDust = smoothstep(0.38, 0.74, fbm3(sd * 11.0 + 3.1));
                    half3 milkyWay = half3(0.11, 0.14, 0.22) * galPlane * saturate(galClump - galDust * 0.35) * deepNight * 0.55 * moonGlareMask;

                    sky += (starColor * bright1 * twinkle * 1.35 + half3(0.84, 0.90, 1.0) * bright2) * starVis * horizonAtten * moonGlareMask;
                    sky += milkyWay * starVis * horizonAtten;
                }

                // Composição física da Lua: soma após a atmosfera (no céu diurno o lado escuro assume o azul do céu na frente).
                half3 col = sky + moonContrib;

                // ---------- 3. Disco do Sol realista (Limb Darkening + achatamento/avermelhamento no horizonte) ----------
                if (d.y > -0.02 && toSun > 0.985)
                {
                    float3 sunRight = normalize(cross(abs(sunDir.y) < 0.95 ? float3(0, 1, 0) : float3(0, 0, 1), sunDir));
                    float3 sunUp = normalize(cross(sunDir, sunRight));
                    float3 perpS = d - sunDir * toSun;
                    float lowHorizon = 1.0 - smoothstep(0.0, 0.22, sunAlt);
                    // Leve achatamento refrativo vertical perto do horizonte.
                    float2 sunUV = float2(dot(perpS, sunRight), dot(perpS, sunUp) * lerp(1.0, 1.15, lowHorizon)) / max(0.001, sunAngRad);
                    float sr2 = dot(sunUV, sunUV);
                    if (sr2 < 2.2)
                    {
                        float sr = sqrt(max(sr2, 0.0));
                        float saa = clamp(pixelAng / max(0.001, sunAngRad) * 1.25, 0.02, 0.10);
                        float sunDisc = 1.0 - smoothstep(1.0 - saa, 1.0 + saa, sr);
                        float muSun = sqrt(saturate(1.0 - sr2));
                        // Limb darkening real: centro branco-quente intenso, borda levemente mais alaranjada.
                        float limb = 0.42 + 0.58 * pow(muSun, 0.52);
                        half3 photosphere = lerp(sunTint * half3(1.0, 0.72, 0.46), lerp(sunTint, half3(1.0, 0.99, 0.96), 0.48 * (1.0 - lowHorizon)), pow(muSun, 0.65));
                        // Gradiente vertical no pôr do sol: borda inferior mais vermelha que a superior.
                        photosphere *= lerp(half3(1.0, 1.0, 1.0), half3(1.08, 0.72, 0.42), lowHorizon * saturate(-sunUV.y * 0.65 + 0.35));
                        float sunStrength = lerp(13.5, 4.6, lowHorizon);
                        float corona = exp(-sr * 2.6) * 0.45 * (1.0 - lowHorizon * 0.4);
                        float horizonFade = smoothstep(-0.012, 0.018, d.y);
                        col += photosphere * (sunDisc * limb * sunStrength + corona * 2.2) * horizonFade * (1.0 - overcast * 0.95);
                    }
                }

                // ---------- 4. Nuvens iluminadas pelo Sol (dia/pôr do sol) e pela Lua (noite) ----------
                if (d.y > 0.0 && _CloudscapeNubisSky < 0.5)
                {
                    float2 uv = d.xz / (d.y + 0.12);
                    float c = cloud(uv, t);
                    float3 cloudLightDir = lerp(sunDir, moonDir, smoothstep(0.35, 0.75, night));
                    float2 toward = normalize(cloudLightDir.xz + 1e-4) * 0.08;
                    float shade = saturate(cloud(uv + toward, t) - c * 0.35);

                    half3 dayLit = lerp(_CloudLight.rgb, sunTint * half3(1.12, 0.72, 0.46), warmth * 0.85);
                    half3 dayShade = lerp(_CloudShade.rgb, half3(0.34, 0.23, 0.30), warmth * 0.78);
                    half3 cc = lerp(dayLit, dayShade, shade * 0.85);

                    // À noite: nuvens escuras iluminadas prateadas na face voltada para a Lua!
                    half3 nightCloudLit = half3(0.11, 0.15, 0.24) + moonTint * (0.12 * moonPhase * moonVisAbove);
                    half3 nightCloudDark = half3(0.024, 0.034, 0.062);
                    half3 nightCC = lerp(nightCloudLit, nightCloudDark, shade * 0.82);
                    cc = lerp(cc, nightCC, night) * (1.0 - overcast * 0.56);

                    // Silver lining (espalhamento frontal nas bordas finas das nuvens na frente do Sol e da Lua).
                    float edge = saturate(1.0 - c * 0.85) * smoothstep(0.05, 0.55, c);
                    cc += sunTint * pow(saturate(toSun), 7.0) * edge * 1.15 * civilGlow;
                    cc += moonTint * pow(saturate(toMoon), 10.0) * edge * 0.55 * moonPhase * moonVisAbove * night;

                    float fade = smoothstep(0.0, 0.18, d.y);
                    // Nuvens finas deixam o brilho forte do Sol/Lua transparecer parcialmente; nuvens densas bloqueiam.
                    float cloudOpacity = c * fade;
                    col = lerp(col, cc, cloudOpacity);
                }

                return half4(col * _Exposure, 1);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
