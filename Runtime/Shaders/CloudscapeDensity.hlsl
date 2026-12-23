// Densidade das nuvens volumétricas do Cloudscape URP, inspirada nas técnicas públicas do Nubis da Guerrilla:
// SIGGRAPH Advances 2015 (Horizon Zero Dawn), 2017 (Nubis) e 2022 (Nubis, Evolved, "vertical profile model").
// Código próprio. O que vem das palestras está marcado com o ano; o resto é adaptação nossa para URP.
#ifndef FW_NUBIS_INCLUDED
#define FW_NUBIS_INCLUDED

TEXTURE3D(_CloudscapeVolumeBaseNoise);    // 128³: R Perlin-Worley, G/B/A Worley em frequências crescentes (2015)
TEXTURE3D(_CloudscapeVolumeDetailNoise);  // 32³: R/G/B Worley em frequências crescentes (2015)
TEXTURE2D(_CloudscapeVolumeCurl);         // 128²: rotacional 2D para turbulência (2015)
TEXTURE2D(_CloudscapeVolumeWeather);      // 512²: R cobertura em ilhas, G tipo da base, B tipo do topo, A cobertura contínua
SAMPLER(nubis_linear_repeat_sampler);

float4 _CloudscapeVolumeLayer;    // x raio do planeta (m), y base (m), z topo (m), w distância máxima da marcha (m)
float4 _CloudscapeVolumeCover;    // x cobertura global, y ilhas→contínua, z viés do tipo, w bigorna (2017)
float4 _CloudscapeVolumeScales;   // x 1/mapa (m), y 1/ruído base (m), z 1/ruído de detalhe (m), w 1/rotacional (m)
float4 _CloudscapeVolumeWind;     // xy deslocamento do mapa (m), zw deslocamento do ruído (m)
float4 _CloudscapeVolumeShape;    // x erosão de detalhe, y turbulência (m), z extinção (1/m), w inclinação pelo vento (m)
float4 _CloudscapeVolumeHorizon;  // x início da faixa do horizonte (m), y fim, z cobertura no horizonte, w tipo no horizonte
float4 _CloudscapeVolumeLight;    // xyz direção para a luz principal, w passo do cone de luz (m)
float4 _CloudscapeVolumePhase;    // x excentricidade, y brilho prateado, z abertura do prateado, w força do "pó" (2015/2017)
float4 _CloudscapeVolumeCamera;   // xyz posição da câmera, w altura do chão de referência
float4 _CloudscapeVolumeMarch;    // x passos no zênite, y passos no horizonte, z limite de iterações, w escala do mip por distância
float2 _CloudscapeVolumeWindDir;  // direção do vento no plano
float4 _CloudscapeVolumeDebug;    // depuração: x modo de saída, y força cobertura total

float NubisRemap(float v, float a, float b, float c, float d)
{
    return c + (v - a) / (b - a) * (d - c);
}

// Henyey-Greenstein normalizado para que a difusão isotrópica valha 1.
float NubisHG(float cosAngle, float g)
{
    float g2 = g * g;
    return (1.0 - g2) / pow(max(1e-4, 1.0 + g2 - 2.0 * g * cosAngle), 1.5);
}

// Centro do planeta sempre abaixo da câmera: a camada desce em direção ao horizonte (2015).
float3 NubisPlanetCenter()
{
    return float3(_CloudscapeVolumeCamera.x, -_CloudscapeVolumeLayer.x, _CloudscapeVolumeCamera.z);
}

// Intervalo [entrada, saída] da casca de nuvens ao longo do raio. A câmera deve permanecer abaixo da base da camada.
bool NubisLayerSpan(float3 origin, float3 dir, out float tStart, out float tEnd)
{
    float3 o = origin - NubisPlanetCenter();
    float b = dot(o, dir);
    float c = dot(o, o);
    float rIn = _CloudscapeVolumeLayer.x + _CloudscapeVolumeLayer.y;
    float rOut = _CloudscapeVolumeLayer.x + _CloudscapeVolumeLayer.z;
    float dIn = b * b - (c - rIn * rIn);
    float dOut = b * b - (c - rOut * rOut);
    tStart = 0.0;
    tEnd = 0.0;
    if (dOut < 0.0) return false;
    tEnd = -b + sqrt(dOut);
    tStart = dIn > 0.0 ? max(0.0, -b + sqrt(dIn)) : 0.0;
    tEnd = min(tEnd, _CloudscapeVolumeLayer.w);
    return tEnd > tStart;
}

float NubisHeightFraction(float3 p)
{
    float altitude = length(p - NubisPlanetCenter()) - _CloudscapeVolumeLayer.x;
    return saturate((altitude - _CloudscapeVolumeLayer.y) / (_CloudscapeVolumeLayer.z - _CloudscapeVolumeLayer.y));
}

struct NubisWeather
{
    float coverage;
    float typeBottom;
    float typeTop;
};

// Mapa de nuvens (2015/2017; "NDF" 2D em 2022): cobertura e tipo por região do céu.
NubisWeather NubisSampleWeather(float2 xz, float distance)
{
    float4 w = SAMPLE_TEXTURE2D_LOD(_CloudscapeVolumeWeather, nubis_linear_repeat_sampler, (xz + _CloudscapeVolumeWind.xy) * _CloudscapeVolumeScales.x, 0);
    float map = lerp(w.r, w.a, _CloudscapeVolumeCover.y);
    float g = _CloudscapeVolumeCover.x;
    // A cobertura global corrói o mapa: céu limpo deixa só os picos, nublado cobre quase tudo.
    // Mapa com histograma igualado: g é a fração do céu com alguma nuvem; a rampa dá o miolo cheio.
    float coverage = saturate((map - (1.0 - g)) / 0.3);
    NubisWeather o;
    o.typeBottom = saturate(w.g + _CloudscapeVolumeCover.z);
    o.typeTop = saturate(w.b + _CloudscapeVolumeCover.z);
    // 2015: a partir de ~15 km, transição para cúmulos com ~50% de cobertura, para o horizonte nunca ficar vazio.
    float far = smoothstep(_CloudscapeVolumeHorizon.x, _CloudscapeVolumeHorizon.y, distance);
    float horizonCoverage = _CloudscapeVolumeHorizon.z * (0.55 + 0.9 * w.r);
    o.coverage = lerp(coverage, max(coverage, horizonCoverage), far);
    if (_CloudscapeVolumeDebug.y > 0.5) o.coverage = 1.0;
    o.typeTop = lerp(o.typeTop, max(o.typeTop, _CloudscapeVolumeHorizon.w), far);
    o.typeBottom = lerp(o.typeBottom, max(o.typeBottom, _CloudscapeVolumeHorizon.w * 0.7), far);
    return o;
}

// Perfil vertical por tipo (2017: remap da altura; 2022: tipo da base e tipo do topo separados).
// 0 = estrato (fino e baixo), 0,5 = estratocúmulo, 1 = cúmulo (alto).
float NubisVerticalProfile(float h, float typeBottom, float typeTop)
{
    float bottomEnd = lerp(0.04, 0.12, typeBottom);
    float bottom = smoothstep(0.0, bottomEnd * 1.35, h);
    float topStart = lerp(0.14, 0.55, typeTop);
    float topEnd = lerp(0.28, 0.98, typeTop);
    float top = saturate(NubisRemap(h, topStart, topEnd, 1.0, 0.0));
    return bottom * top;
}

// Forma de baixa frequência: só o ruído base (amostra "barata", 2015).
// dimensionalProfile = perfil vertical × cobertura (2022).
float NubisBaseDensity(float3 p, float h, NubisWeather w, float mip, out float dimensionalProfile)
{
    float profile = NubisVerticalProfile(h, w.typeBottom, w.typeTop);
    // 2017: a cobertura incha perto do topo para formar a bigorna dos cúmulos-nimbos.
    float anvil = NubisRemap(saturate((h - 0.7) / 0.1), 0.0, 1.0, 1.0, lerp(1.0, 0.5, _CloudscapeVolumeCover.w));
    float coverage = pow(max(w.coverage, 1e-4), anvil);
    dimensionalProfile = profile * coverage;
    if (dimensionalProfile < 0.01) return 0.0;

    // 2017: deslocamento pelo vento e inclinação com a altura.
    float3 q = p;
    q.xz += _CloudscapeVolumeWind.zw + _CloudscapeVolumeWindDir * (h * _CloudscapeVolumeShape.w);
    float4 n = SAMPLE_TEXTURE3D_LOD(_CloudscapeVolumeBaseNoise, nubis_linear_repeat_sampler, q * _CloudscapeVolumeScales.y, mip);
    // 2015/2017: o Worley em frequências crescentes corrói a borda do Perlin-Worley e deixa as "couves-flores".
    float worley = n.g * 0.625 + n.b * 0.25 + n.a * 0.125;
    // Varia a altitude local da condensação usando os mesmos canais da forma.
    // As reentrâncias também entram nas amostras de luz e nas sombras do chão.
    float hollows = (1 - smoothstep(.02, .19, h)) * (1 - worley);
    dimensionalProfile *= 1 - hollows * lerp(.64, .24, _CloudscapeVolumeCover.y);
    // Adaptação: com o céu fechado (nuvem contínua) a erosão diminui, senão o "nublado" fica cheio de buracos.
    float baseNoise = saturate(NubisRemap(n.r, (1.0 - worley) * lerp(0.55, 0.22, _CloudscapeVolumeCover.y), 1.0, 0.0, 1.0));
    // 2022: erosão pelo perfil dimensional.
    return saturate(baseNoise - (1.0 - dimensionalProfile));
}

// Detalhe de alta frequência, aplicado como erosão da borda da forma base (2015/2017).
float NubisFullDensity(float3 p, float h, float baseDensity, float mip, float distance)
{
    float2 curl = SAMPLE_TEXTURE2D_LOD(_CloudscapeVolumeCurl, nubis_linear_repeat_sampler, p.xz * _CloudscapeVolumeScales.w, 0).rg * 2.0 - 1.0;
    float3 q = p;
    q.xz += curl * (_CloudscapeVolumeShape.y * (1.0 - h)) + _CloudscapeVolumeWind.zw * 1.6;
    q.y += curl.x * _CloudscapeVolumeShape.y * 0.35;
    float3 dn = SAMPLE_TEXTURE3D_LOD(_CloudscapeVolumeDetailNoise, nubis_linear_repeat_sampler, q * _CloudscapeVolumeScales.z, mip).rgb;
    float detail = dot(dn, float3(.44, .36, .20));
    // Segunda escala nas bordas, girada para quebrar o contorno liso das células.
    float wisps = SAMPLE_TEXTURE3D_LOD(_CloudscapeVolumeDetailNoise, nubis_linear_repeat_sampler,
        q.zxy * (_CloudscapeVolumeScales.z * 2.83) + dn * .11, mip).g;
    detail = saturate(.5 + (detail - .5) * 1.38 + (wisps - .5) * .44);
    // 2015: Worley invertido na base dá fiapos; no topo, couve-flor.
    float modifier = lerp(detail, 1.0 - detail, saturate(h * 8.0));
    // Adaptação: o detalhe some com a distância, onde o mip já o borraria.
    float erosion = modifier * _CloudscapeVolumeShape.x * lerp(1.0, 0.48, saturate(distance / 24000.0));
    float density = saturate(NubisRemap(baseDensity, erosion, 1.0, 0.0, 1.0));
    // Fiapos translúcidos nas bordas, sem engrossar a primeira amostra quase vazia.
    return density * (1.62 - .62 * density) * smoothstep(0, .085, density);
}

float NubisDensityAt(float3 p, float distance, float mip)
{
    float h = NubisHeightFraction(p);
    NubisWeather w = NubisSampleWeather(p.xz, distance);
    float profile;
    return NubisBaseDensity(p, h, w, mip, profile);
}

float NubisDetailedDensityAt(float3 p, float distance, float mip)
{
    float h = NubisHeightFraction(p);
    NubisWeather w = NubisSampleWeather(p.xz, distance);
    float profile;
    float base = NubisBaseDensity(p, h, w, mip, profile);
    return base > 0.0 ? NubisFullDensity(p, h, base, mip, distance) : 0.0;
}

// Amostras de luz: 5 num cone em direção ao sol com mip crescente (2017) + 1 longe, para sombras de outras nuvens (2015).
// 2015: as amostras usam o detalhe completo enquanto a opacidade do raio está abaixo de 0,3; depois, só a forma base.
float NubisLightOpticalDepth(float3 p, float distance, float baseMip, bool detailed)
{
    static const float3 kernel[6] =
    {
        float3( 0.38, -0.24,  0.12), float3(-0.31,  0.17,  0.36), float3( 0.07,  0.42, -0.29),
        float3(-0.18, -0.39, -0.33), float3( 0.41,  0.09, -0.22), float3(-0.02, -0.11,  0.44)
    };
    float3 L = _CloudscapeVolumeLight.xyz;
    float step = _CloudscapeVolumeLight.w;
    float t = 0.0;
    float depth = 0.0;
    [unroll] for (int i = 0; i < 5; i++)
    {
        float len = step * (1.0 + i * 0.75);
        t += len;
        float3 s = p + L * t + kernel[i] * (t * 0.45);
        float d = detailed && i < 3 ? NubisDetailedDensityAt(s, distance + t, baseMip + i * 0.5)
                                    : NubisDensityAt(s, distance + t, baseMip + i * 0.5);
        depth += d * len;
    }
    float farLen = step * 14.0;
    depth += NubisDensityAt(p + L * (t + farLen) + kernel[5] * farLen * 0.3, distance + t + farLen, baseMip + 2.0) * farLen;
    return depth * _CloudscapeVolumeShape.z;
}

#endif
