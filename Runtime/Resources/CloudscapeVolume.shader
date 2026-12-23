// Renderizador volumétrico do Cloudscape URP, inspirado na pesquisa pública sobre Nubis (implementação própria).
// Passada 0: marcha de raios em 1/16 dos pixels da meia resolução (2015: um pixel de cada bloco 4×4 por quadro).
// Passada 1: reprojeção temporal do histórico, com o movimento do vento (2015/2017/2022).
// Passada 2: composição sobre o céu, com névoa por distância (2017: fator de mistura atmosférico).
// Passada 3: mapa de sombra das nuvens para o cookie do sol (adaptação nossa: o "vertical profile model" não sombreia o chão).
Shader "Hidden/Cloudscape/Volume"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "../Shaders/CloudscapeDensity.hlsl"

        TEXTURE2D(_CloudscapeVolumeTraceTex);
        TEXTURE2D(_CloudscapeVolumeHistoryTex);
        TEXTURE2D(_CloudscapeVolumeResolvedTex);
        TEXTURE2D_FLOAT(_CloudscapeVolumeDepthTex);
        SAMPLER(nubis_linear_clamp_sampler);

        float4 _CloudscapeVolumeTrace;        // x,y tamanho do traçado, z lado do bloco, w quadro
        float4 _CloudscapeVolumeJitter;       // xy pixel do bloco traçado neste quadro, z histórico válido, w profundidade disponível
        float4 _CloudscapeVolumeHistorySize;  // x,y tamanho do histórico, z,w inversos
        float4x4 _CloudscapeVolumeInvViewProj;
        float4x4 _CloudscapeVolumePrevViewProj;
        float4 _CloudscapeVolumePrevCamera;
        float4 _CloudscapeVolumeMotion;       // xy deslocamento das nuvens desde o quadro anterior (m)
        float4 _CloudscapeVolumeComposite;    // x exposição, y distância da névoa (m)
        float4 _CloudscapeVolumeSunColor;
        float4 _CloudscapeVolumeAmbientColor;
        float4 _CloudscapeVolumeShadowOrigin, _CloudscapeVolumeShadowRight, _CloudscapeVolumeShadowUp, _CloudscapeVolumeShadowFwd;
        float4 _CloudscapeVolumeShadowParams; // xy centro no espaço da luz, z tamanho (m), w altura do chão
        float4 _CloudscapeVolumeShadowLook;   // x luz mínima sob nuvem densa, y opacidade

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        Varyings Vert(uint vertexID : SV_VertexID)
        {
            Varyings o;
            o.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
            o.uv = GetFullScreenTriangleTexCoord(vertexID);
            return o;
        }

        Varyings VertFar(uint vertexID : SV_VertexID)
        {
            Varyings o;
            o.positionCS = GetFullScreenTriangleVertexPosition(vertexID, UNITY_RAW_FAR_CLIP_VALUE);
            o.uv = GetFullScreenTriangleTexCoord(vertexID);
            return o;
        }

        float3 NubisRayDir(float2 uv)
        {
            float4 p = mul(_CloudscapeVolumeInvViewProj, float4(uv * 2.0 - 1.0, 1.0, 1.0));
            return normalize(p.xyz / p.w);
        }

        bool IsSky(float rawDepth)
        {
        #if UNITY_REVERSED_Z
            return rawDepth <= 1e-7;
        #else
            return rawDepth >= 1.0 - 1e-7;
        #endif
        }

        // 2017: só marcha onde o céu aparece ou pode aparecer no próximo quadro (margem de meio bloco).
        bool BlockSeesSky(float2 cell)
        {
            if (_CloudscapeVolumeJitter.w < 0.5) return true;
            float2 lo = (cell * _CloudscapeVolumeTrace.z - 0.5 * _CloudscapeVolumeTrace.z) * _CloudscapeVolumeHistorySize.zw;
            float2 hi = ((cell + 1.0) * _CloudscapeVolumeTrace.z + 0.5 * _CloudscapeVolumeTrace.z) * _CloudscapeVolumeHistorySize.zw;
            [unroll] for (int y = 0; y < 3; y++)
            [unroll] for (int x = 0; x < 3; x++)
            {
                float2 uv = saturate(lerp(lo, hi, float2(x, y) * 0.5));
                if (IsSky(SAMPLE_TEXTURE2D_LOD(_CloudscapeVolumeDepthTex, nubis_linear_clamp_sampler, uv, 0).r)) return true;
            }
            return false;
        }

        float StaticHash(float2 pixel)
        {
            return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
        }

        // Marcha pela casca esférica: passos grandes e baratos até achar nuvem, um passo atrás e
        // passos curtos com todo o detalhe; 10 amostras vazias seguidas voltam ao passo barato (2015/2017).
        float4 NubisMarch(float3 ro, float3 rd, float2 pixel)
        {
            float tStart, tEnd;
            if (rd.y < -0.03 || !NubisLayerSpan(ro, rd, tStart, tEnd))
                return float4(0.0, 0.0, _CloudscapeVolumeLayer.w * 0.001, 1.0);

            float steps = lerp(_CloudscapeVolumeMarch.y, _CloudscapeVolumeMarch.x, saturate(rd.y * 1.6));
            float bigStep = (tEnd - tStart) / steps;
            float smallStep = bigStep * 0.45;
            float t = tStart + bigStep * StaticHash(pixel);

            float cosVL = dot(rd, _CloudscapeVolumeLight.xyz);
            // 2017: dois lóbulos de Henyey-Greenstein combinados por max() para o contorno prateado.
            float phase = max(NubisHG(cosVL, _CloudscapeVolumePhase.x), _CloudscapeVolumePhase.y * NubisHG(cosVL, 0.99 - _CloudscapeVolumePhase.z));
            float phase2 = NubisHG(cosVL, 0.2);
            // 2015: o efeito "pó" (bordas escuras) depende da vista: some olhando para o sol.
            float powderView = _CloudscapeVolumePhase.w * saturate(0.5 - 0.5 * cosVL);
            float fadeStart = _CloudscapeVolumeLayer.w * 0.72;

            float transmittance = 1.0, direct = 0.0, ambient = 0.0, distSum = 0.0, weightSum = 0.0;
            bool detailed = false;
            int empty = 0;
            int maxIter = (int)_CloudscapeVolumeMarch.z;
            [loop] for (int it = 0; it < maxIter; it++)
            {
                if (t >= tEnd || transmittance < 0.01) break;
                float3 p = ro + rd * t;
                float mip = log2(1.0 + t * _CloudscapeVolumeMarch.w);                       // 2023: mip pela distância
                float h = NubisHeightFraction(p);
                NubisWeather w = NubisSampleWeather(p.xz, t);
                float profile;
                float base = NubisBaseDensity(p, h, w, mip, profile);
                if (!detailed)
                {
                    if (base > 0.0)
                    {
                        detailed = true;
                        empty = 0;
                        t = max(tStart, t - bigStep);
                        continue;
                    }
                    t += bigStep;
                    continue;
                }

                float density = base > 0.0 ? NubisFullDensity(p, h, base, mip, t) : 0.0;
                if (density > 0.0)
                {
                    empty = 0;
                    density *= 1.0 - smoothstep(fadeStart, _CloudscapeVolumeLayer.w, t);
                    float sigma = density * _CloudscapeVolumeShape.z;
                    // 2017: luz só onde há densidade.
                    float lightDepth = NubisLightOpticalDepth(p, t, mip + 1.0, transmittance > 0.7);
                    float beer = exp(-lightDepth);                                // Beer-Lambert
                    // 2022: espalhamento múltiplo = perfil × cobertura·tipo × luz atenuada × altura.
                    // A atenuação suave exp(-d/4) vem do max() de 2017 (aproximação de Wrenninge).
                    float ms = saturate(NubisRemap(profile, 0.1, 1.0, 0.0, 1.0)) *
                               pow(saturate(w.coverage * max(w.typeTop, 0.25)), 0.25) *
                               max(exp(-lightDepth * 0.25), 1.0 / (1.0 + 0.11 * lightDepth)) * sqrt(max(h, 0.04));
                    // Adaptação: o termo 1/(1 + 0,11 d) imita a transmissão difusa de nuvem espessa (~15% em d = 50);
                    // só com exp(-d/4) a base de um cúmulo grande ficava preta.
                    // 2017: probabilidade de luz entrar (profundidade × altura): bordas e bases escuras.
                    float depthProbability = 0.05 + pow(saturate(density), lerp(0.5, 2.0, saturate((h - 0.3) / 0.55)));
                    float verticalProbability = pow(saturate(NubisRemap(h, 0.07, 0.14, 0.1, 1.0)), 0.8);
                    float inScatter = lerp(0.55, 1.0, verticalProbability) * lerp(1.0, depthProbability, powderView);
                    float directEnergy = (beer * min(phase, 2.4) * .58 + .82 * ms * phase2) * inScatter;
                    // 2022: ambiente = (1 - perfil dimensional)^0,5; 2015: o céu ilumina mais em cima.
                    // Luz indireta sob a base e nas cavidades da nuvem.
                    float ambientEnergy = lerp(.56, .87, sqrt(saturate(1.0 - profile))) * lerp(.79, 1.0, h);
                    // 2023: o ambiente também é atenuado pela densidade acima (lá, num volume pré-calculado;
                    // aqui, uma amostra da forma base 150 m acima).
                    ambientEnergy *= exp(-NubisDensityAt(p + float3(0.0, 150.0, 0.0), t, mip + 1.0) * _CloudscapeVolumeShape.z * 28.0);

                    float stepT = exp(-sigma * smallStep);
                    float weight = transmittance * (1.0 - stepT);
                    direct += weight * directEnergy;
                    ambient += weight * ambientEnergy;
                    distSum += weight * t;
                    weightSum += weight;
                    transmittance *= stepT;
                }
                else if (++empty >= 10)
                {
                    detailed = false;
                }
                t += smallStep;
            }
            float distance = weightSum > 1e-4 ? distSum / weightSum : tStart;
            return float4(direct, ambient, distance * 0.001, transmittance);
        }

        float4 FragTrace(Varyings input) : SV_Target
        {
            float2 cell = floor(input.uv * _CloudscapeVolumeTrace.xy);
            float2 pixel = cell * _CloudscapeVolumeTrace.z + _CloudscapeVolumeJitter.xy;
            if (!BlockSeesSky(cell)) return float4(0.0, 0.0, -1.0, 1.0);
            float2 uv = (pixel + 0.5) * _CloudscapeVolumeHistorySize.zw;
            return NubisMarch(_CloudscapeVolumeCamera.xyz, NubisRayDir(uv), pixel);
        }

        // Bilinear que ignora amostras inválidas (blocos sem céu, distância < 0).
        float4 SampleValid(TEXTURE2D_PARAM(tex, unusedSampler), float2 uv, float2 size, out float weight)
        {
            float2 p = uv * size - 0.5;
            float2 i0 = floor(p);
            float2 f = p - i0;
            float4 sum = 0.0;
            weight = 0.0;
            [unroll] for (int k = 0; k < 4; k++)
            {
                float2 o = float2(k & 1, k >> 1);
                float2 c = clamp(i0 + o, 0.0, size - 1.0);
                float4 v = LOAD_TEXTURE2D_LOD(tex, (int2)c, 0);
                float wk = (o.x > 0.5 ? f.x : 1.0 - f.x) * (o.y > 0.5 ? f.y : 1.0 - f.y);
                wk *= v.z >= 0.0 ? 1.0 : 0.0;
                sum += v * wk;
                weight += wk;
            }
            return weight > 1e-4 ? sum / weight : float4(0.0, 0.0, -1.0, 1.0);
        }

        float4 FragResolve(Varyings input) : SV_Target
        {
            float2 pixel = floor(input.uv * _CloudscapeVolumeHistorySize.xy);
            float2 cell = floor(pixel / _CloudscapeVolumeTrace.z);
            float2 sub = pixel - cell * _CloudscapeVolumeTrace.z;
            float4 fresh = LOAD_TEXTURE2D_LOD(_CloudscapeVolumeTraceTex, (int2)cell, 0);
            if (all(abs(sub - _CloudscapeVolumeJitter.xy) < 0.5)) return fresh;

            float currentWeight;
            float4 current = SampleValid(TEXTURE2D_ARGS(_CloudscapeVolumeTraceTex, nubis_linear_clamp_sampler),
                (pixel + 0.5) * _CloudscapeVolumeHistorySize.zw, _CloudscapeVolumeTrace.xy, currentWeight);
            if (_CloudscapeVolumeJitter.z > 0.5)
            {
                // 2022: a posição da nuvem vem da distância traçada agora; o vento entra na reprojeção.
                float distance = (currentWeight > 1e-3 ? current.z : max(fresh.z, 0.0)) * 1000.0;
                distance = max(distance, 500.0);
                float3 world = _CloudscapeVolumeCamera.xyz + NubisRayDir((pixel + 0.5) * _CloudscapeVolumeHistorySize.zw) * distance;
                float3 previous = world - float3(_CloudscapeVolumeMotion.x, 0.0, _CloudscapeVolumeMotion.y) - _CloudscapeVolumePrevCamera.xyz;
                float4 clip = mul(_CloudscapeVolumePrevViewProj, float4(previous, 1.0));
                float2 prevUV = clip.xy / max(clip.w, 1e-5) * 0.5 + 0.5;
                if (clip.w > 0.0 && all(prevUV > 0.0) && all(prevUV < 1.0))
                {
                    float historyWeight;
                    float4 history = SampleValid(TEXTURE2D_ARGS(_CloudscapeVolumeHistoryTex, nubis_linear_clamp_sampler),
                        prevUV, _CloudscapeVolumeHistorySize.xy, historyWeight);
                    if (historyWeight > 0.25) return history;
                }
            }
            // 2015: onde não dá para reprojetar (borda da tela), usa o traçado de baixa resolução.
            return currentWeight > 1e-3 ? current : fresh;
        }

        half4 FragComposite(Varyings input) : SV_Target
        {
            // 2022: um desfoque de 1-2 pixels na reconstrução (tabela PS4/PS5, "blur scale").
            float weight = 0.0, w;
            float4 c = 0.0;
            float2 o = 0.18 * _CloudscapeVolumeHistorySize.zw;
            [unroll] for (int k = 0; k < 4; k++)
            {
                float2 offset = float2((k & 1) ? o.x : -o.x, (k & 2) ? o.y : -o.y);
                float4 v = SampleValid(TEXTURE2D_ARGS(_CloudscapeVolumeResolvedTex, nubis_linear_clamp_sampler),
                    input.uv + offset, _CloudscapeVolumeHistorySize.xy, w);
                c += v * w;
                weight += w;
            }
            c = weight > 1e-3 ? c / weight : float4(0.0, 0.0, -1.0, 1.0);
            weight *= 0.25;
            if (_CloudscapeVolumeDebug.x > 0.5 && _CloudscapeVolumeDebug.x < 1.5) return half4(1.0, 0.0, 1.0, 0.0);
            if (_CloudscapeVolumeDebug.x > 1.5) return half4(weight < 1e-3 ? 1.0 : 1.0 - c.a, saturate(c.z / 42.0), weight < 1e-3 ? 1.0 : saturate(c.r), 0.0);
            if (weight < 1e-3) return half4(0.0, 0.0, 0.0, 1.0);
            // 2017: mistura com a atmosfera pela distância da nuvem (aqui, o céu já desenhado atrás).
            float haze = 1.0 - exp(-c.z * 1000.0 / _CloudscapeVolumeComposite.y);
            float3 radiance = (_CloudscapeVolumeSunColor.rgb * c.r + _CloudscapeVolumeAmbientColor.rgb * c.g) * _CloudscapeVolumeComposite.x;
            // Comprimir só os realces da luz prateada, em cor não pré-multiplicada.
            float peak = max(radiance.r, max(radiance.g, radiance.b)) / max(.001, 1 - c.a);
            float excess = max(0, peak - .64);
            radiance *= (min(peak, .64) + excess / (1 + excess * 1.85)) / max(.0001, peak);
            float behind = c.a + (1.0 - c.a) * haze;
            return half4(radiance * (1.0 - haze), behind);
        }

        float4 FragShadow(Varyings input) : SV_Target
        {
            float2 ls = _CloudscapeVolumeShadowParams.xy + (input.uv - 0.5) * _CloudscapeVolumeShadowParams.z;
            float3 q = _CloudscapeVolumeShadowOrigin.xyz + _CloudscapeVolumeShadowRight.xyz * ls.x + _CloudscapeVolumeShadowUp.xyz * ls.y;
            float3 fwd = _CloudscapeVolumeShadowFwd.xyz;
            float3 ground = q + fwd * ((_CloudscapeVolumeShadowParams.w - q.y) / min(fwd.y, -0.05));
            float3 L = -fwd;
            float tStart, tEnd;
            if (!NubisLayerSpan(ground, L, tStart, tEnd)) return 1.0;
            tEnd = min(tEnd, tStart + 7000.0);
            const int count = 12;
            float step = (tEnd - tStart) / count;
            float depth = 0.0;
            [unroll] for (int k = 0; k < count; k++)
            {
                float3 p = ground + L * (tStart + (k + 0.5) * step);
                depth += NubisDensityAt(p, length(p - _CloudscapeVolumeCamera.xyz), 1.0) * step;
            }
            float transmittance = exp(-depth * _CloudscapeVolumeShape.z * _CloudscapeVolumeShadowLook.y);
            float light = lerp(_CloudscapeVolumeShadowLook.x, 1.0, transmittance);
            return float4(light, light, light, 1.0);
        }
        ENDHLSL

        Pass
        {
            Name "Trace"
            ZTest Always
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragTrace
            ENDHLSL
        }

        Pass
        {
            Name "Resolve"
            ZTest Always
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragResolve
            ENDHLSL
        }

        Pass
        {
            Name "Composite"
            ZTest LEqual
            Blend One SrcAlpha
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VertFar
            #pragma fragment FragComposite
            ENDHLSL
        }

        Pass
        {
            Name "Shadow"
            ZTest Always
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragShadow
            ENDHLSL
        }
    }
    Fallback Off
}
