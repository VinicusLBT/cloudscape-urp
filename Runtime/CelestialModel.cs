using UnityEngine;

namespace Cloudscape.URP
{
    /// <summary>
    /// Estado astronômico e fotométrico instantâneo do Sol, da Lua e da abóbada celeste
    /// para um observador na Terra. Puro e determinístico.
    /// </summary>
    public readonly struct CelestialState
    {
        public readonly Vector3 SunDir;           // Direção observador -> Sol (unitário, 360°)
        public readonly Vector3 MoonDir;          // Direção observador -> Lua (unitário, 360°)
        public readonly Vector3 MoonRight;        // Eixo tangente Leste da face lunar (trava de maré)
        public readonly Vector3 MoonUp;           // Eixo tangente Norte da face lunar (ângulo paralático real)
        public readonly Vector3 PrimaryLightRay;  // Direção dos raios da Directional Light (fonte -> chão)
        public readonly Color SunTransmittance;   // Cor física do Sol filtrada pela massa de ar
        public readonly Color MoonTransmittance;  // Cor física da Lua filtrada pela massa de ar
        public readonly Color LightColor;         // Cor final da Directional Light (Sol ou Lua)
        public readonly float LightIntensity;     // Intensidade final da Directional Light
        public readonly float ShadowStrength;     // Força de sombra (nítida de dia, suave sob luar/nuvens)
        public readonly float SunAltitude;        // sin(altitude solar) [-1..1]
        public readonly float MoonAltitude;       // sin(altitude lunar) [-1..1]
        public readonly float MoonPhase;          // Fração iluminada real da Lua [0..1] = (1 - dot(Sun, Moon)) / 2
        public readonly float MoonElongationDeg;  // Ângulo Sol-Terra-Lua [0..360)
        public readonly float Earthshine;         // Intensidade de luz cinérea na face escura da Lua
        public readonly float Warmth;             // Calor crepuscular do horizonte [0..1]
        public readonly float Night;              // Fator noturno [0..1] (0 = dia, 1 = noite)
        public readonly float DeepNight;          // Noite astronômica profunda para estrelas/Via Láctea [0..1]
        public readonly float SiderealAngleRad;   // Rotação sideral acumulada da esfera celeste
        public readonly bool MoonlightActive;     // Verdadeiro quando a luz direcional representa o luar

        public CelestialState(
            Vector3 sunDir, Vector3 moonDir, Vector3 moonRight, Vector3 moonUp, Vector3 primaryLightRay,
            Color sunTransmittance, Color moonTransmittance, Color lightColor,
            float lightIntensity, float shadowStrength, float sunAltitude, float moonAltitude,
            float moonPhase, float moonElongationDeg, float earthshine,
            float warmth, float night, float deepNight, float siderealAngleRad, bool moonlightActive)
        {
            SunDir = sunDir;
            MoonDir = moonDir;
            MoonRight = moonRight;
            MoonUp = moonUp;
            PrimaryLightRay = primaryLightRay;
            SunTransmittance = sunTransmittance;
            MoonTransmittance = moonTransmittance;
            LightColor = lightColor;
            LightIntensity = lightIntensity;
            ShadowStrength = shadowStrength;
            SunAltitude = sunAltitude;
            MoonAltitude = moonAltitude;
            MoonPhase = moonPhase;
            MoonElongationDeg = moonElongationDeg;
            Earthshine = earthshine;
            Warmth = warmth;
            Night = night;
            DeepNight = deepNight;
            SiderealAngleRad = siderealAngleRad;
            MoonlightActive = moonlightActive;
        }
    }

    /// <summary>
    /// Modelo astronômico realista de Sol e Lua:
    /// - Latitude real (-23.5°), obliquidade da eclíptica (23.44°), inclinação orbital lunar (5.145°).
    /// - Período sinódico real (29.53059 dias solares), gerando fases verdadeiras e atraso diário de ~50 min.
    /// - Trava de maré lunar com rotação paralática natural ao cruzar o céu.
    /// - Extinção atmosférica (massa de ar Kasten-Young + Rayleigh) avermelhando Sol e Lua no horizonte.
    /// - Transição suave de luz direcional Sol <-> Lua durante o crepúsculo sem saltos de sombra.
    /// </summary>
    public static class CelestialModel
    {
        public const float ObserverLatitudeDeg = -23.5f;      // Trópico de Capricórnio (Hemisfério Sul)
        public const float EarthObliquityDeg = 23.439f;       // Inclinação axial da Terra
        public const float SolarEclipticLonDeg = 22f;         // Estação intermediária (declinação solar ~+8.5°)
        public const float LunarInclinationDeg = 5.145f;      // Inclinação da órbita lunar sobre a eclíptica
        public const float LunarNodeLonDeg = 40f;             // Nó ascendente da órbita lunar
        public const float SynodicMonthDays = 29.530588853f;  // Mês sinódico real em dias solares
        public const float DefaultElongationDeg = 148f;       // Gibosa crescente (~92%): nasce no pôr do sol, alta às 22h
        public const float SceneNorthYawDeg = 39f;            // Orientação do Norte celeste na cena Unity

        /// <summary>Raio angular visual da Lua (rad): ~2.3° de diâmetro para compensar a ilusão lunar em tela.</summary>
        public const float MoonAngularRadiusRad = 0.0205f;
        /// <summary>Raio angular visual do Sol (rad): ~1.5° de diâmetro com limb darkening.</summary>
        public const float SunAngularRadiusRad = 0.0132f;

        static readonly float LatRad = ObserverLatitudeDeg * Mathf.Deg2Rad;
        static readonly float SinLat = Mathf.Sin(LatRad);
        static readonly float CosLat = Mathf.Cos(LatRad);
        static readonly float ObliquityRad = EarthObliquityDeg * Mathf.Deg2Rad;
        static readonly float SinObl = Mathf.Sin(ObliquityRad);
        static readonly float CosObl = Mathf.Cos(ObliquityRad);
        static readonly Quaternion NorthRotation = Quaternion.Euler(0f, SceneNorthYawDeg, 0f);
        static readonly Vector3 CelestialNorthPole = ToWorld(0f, SinLat, CosLat).normalized;

        /// <summary>
        /// Avalia Sol, Lua e iluminação para a hora solar [0..24), dias decorridos (para avanço sinódico)
        /// e cobertura de nuvens [0..1].
        /// </summary>
        public static CelestialState Evaluate(float solarHour, float elapsedDays, float cloudCover,
            float baseElongationDeg = DefaultElongationDeg)
        {
            cloudCover = Mathf.Clamp01(cloudCover);

            // 1. Posição real do Sol (declinação solar a partir da longitude eclíptica).
            float sunLonRad = (SolarEclipticLonDeg + elapsedDays * (360f / 365.2422f)) * Mathf.Deg2Rad;
            float sunDeclRad = Mathf.Asin(Mathf.Clamp(SinObl * Mathf.Sin(sunLonRad), -0.999f, 0.999f));
            float sunHourAngleRad = (solarHour - 12f) * 15f * Mathf.Deg2Rad;
            Vector3 sunDir = EquatorialToWorld(sunHourAngleRad, sunDeclRad);
            float sunAlt = sunDir.y;

            // 2. Posição real da Lua (órbita inclinada 5.145° + avanço sinódico real de 360° / 29.53059 dias).
            float elongationDeg = Mathf.Repeat(baseElongationDeg + elapsedDays * (360f / SynodicMonthDays), 360f);
            float elongationRad = elongationDeg * Mathf.Deg2Rad;
            float moonLonRad = sunLonRad + elongationRad;
            float nodeRad = LunarNodeLonDeg * Mathf.Deg2Rad;
            float moonLatRad = LunarInclinationDeg * Mathf.Deg2Rad * Mathf.Sin(moonLonRad - nodeRad);
            float sinMoonDecl = Mathf.Sin(moonLatRad) * CosObl + Mathf.Cos(moonLatRad) * SinObl * Mathf.Sin(moonLonRad);
            float moonDeclRad = Mathf.Asin(Mathf.Clamp(sinMoonDecl, -0.999f, 0.999f));
            float moonHourAngleRad = sunHourAngleRad - elongationRad;
            Vector3 moonDir = EquatorialToWorld(moonHourAngleRad, moonDeclRad);
            float moonAlt = moonDir.y;

            // 3. Base tangente da Lua (trava de maré + ângulo paralático natural ao cruzar o céu).
            Vector3 moonUp = CelestialNorthPole - moonDir * Vector3.Dot(CelestialNorthPole, moonDir);
            if (moonUp.sqrMagnitude < 1e-5f) moonUp = Vector3.up - moonDir * moonDir.y;
            moonUp.Normalize();
            Vector3 moonRight = Vector3.Cross(moonUp, moonDir).normalized;
            moonUp = Vector3.Cross(moonDir, moonRight).normalized;

            // 4. Fase física iluminada da Lua = (1 - cos(ângulo Sol-Lua)) / 2.
            float cosPhase = Mathf.Clamp(Vector3.Dot(sunDir, moonDir), -1f, 1f);
            float moonPhase = 0.5f * (1f - cosPhase);
            // Luz cinérea (earthshine): maior quando a Terra está "cheia" vista da Lua (fases crescentes/nova).
            float earthshine = Mathf.Lerp(0.015f, 0.075f, 1f - moonPhase);

            // 5. Crepúsculo real: civil (0° a -6°), náutico (-6° a -12°), astronômico (-12° a -18°).
            // sin(-6°) = -0.1045, sin(-12°) = -0.2079, sin(-18°) = -0.3090, sin(+5°) = +0.0872.
            float night = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.06f, -0.18f, sunAlt));
            float deepNight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.04f, -0.26f, sunAlt));
            float warmth = (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.02f, 0.36f, sunAlt)))
                         * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.22f, -0.02f, sunAlt));

            // 6. Transmitância atmosférica física (Rayleigh + massa de ar) para Sol e Lua.
            Color sunTrans = AtmosphericTransmittance(sunAlt, isMoon: false);
            Color moonTrans = AtmosphericTransmittance(moonAlt, isMoon: true);

            // 7. Transição contínua da Directional Light entre Sol e Luar (sem salto de sombras!).
            // Sol apaga suavemente até ~0 logo abaixo do horizonte (-2.5°); luar só assume depois que a luz solar direta cai.
            float sunHorizonFade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.045f, 0.12f, sunAlt));
            float sunDirectPower = Mathf.Lerp(1.18f, 1.66f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.05f, 0.65f, sunAlt)))
                                 * sunHorizonFade * (1f - cloudCover * 0.56f);

            // Luar real: curva de oposição lunar (cheia brilha bem mais que meia-lua), escalada para boa legibilidade noturna.
            float moonHorizonFade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.02f, 0.16f, moonAlt));
            float phaseBrightness = Mathf.Lerp(0.18f, 1f, Mathf.Pow(moonPhase, 1.35f));
            float moonDirectPower = 0.62f * phaseBrightness * moonHorizonFade * (1f - cloudCover * 0.60f)
                                  * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.015f, -0.12f, sunAlt));

            bool moonlightActive = (sunDirectPower <= 0.08f && moonDirectPower > sunDirectPower) || sunAlt < -0.045f;
            Vector3 ray;
            Color lightColor;
            float lightIntensity;
            float shadowStrength;

            if (!moonlightActive)
            {
                ray = -sunDir;
                ray.y = Mathf.Min(-0.085f, ray.y);
                ray.Normalize();
                // Mistura transmitância física com branco solar para evitar luz excessivamente saturada em gameplay.
                lightColor = Color.Lerp(new Color(1f, 0.972f, 0.925f), sunTrans, Mathf.Clamp01(0.28f + warmth * 0.62f));
                lightIntensity = sunDirectPower;
                // Nublado ainda marca a sombra das árvores (antes caía para 0,42 e o chão ficava chapado).
                shadowStrength = Mathf.Lerp(0.92f, 0.62f, cloudCover) * Mathf.Lerp(0.45f, 1f, sunHorizonFade);
            }
            else if (moonAlt > -0.02f && moonDirectPower > 0.05f)
            {
                ray = -moonDir;
                ray.y = Mathf.Min(-0.095f, ray.y);
                ray.Normalize();
                // Luar prateado-azulado quando alto, levemente dourado quando nasce baixo no horizonte.
                var silverBlue = new Color(0.66f, 0.77f, 0.98f);
                var lowMoonTint = new Color(
                    Mathf.Lerp(silverBlue.r, moonTrans.r, 0.45f),
                    Mathf.Lerp(silverBlue.g, moonTrans.g, 0.45f),
                    Mathf.Lerp(silverBlue.b, moonTrans.b, 0.45f));
                float lowFactor = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.02f, 0.25f, moonAlt));
                lightColor = Color.Lerp(silverBlue, lowMoonTint, lowFactor);
                lightIntensity = Mathf.Max(0.14f, moonDirectPower);
                shadowStrength = Mathf.Lerp(0.68f, 0.24f, cloudCover) * Mathf.Clamp01(moonPhase * 0.7f + 0.3f) * moonHorizonFade;
            }
            else
            {
                // Lua abaixo do horizonte à noite: brilho celeste zenital muito suave para manter visibilidade mínima.
                ray = new Vector3(-0.22f, -0.94f, -0.25f).normalized;
                lightColor = new Color(0.42f, 0.54f, 0.78f);
                lightIntensity = 0.16f * (1f - cloudCover * 0.35f);
                shadowStrength = 0.22f;
            }

            // Rotação sideral contínua (estrelas giram ~360.9856° por dia solar).
            float siderealAngleRad = (solarHour / 24f + elapsedDays * 1.0027379f) * Mathf.PI * 2f;

            return new CelestialState(
                sunDir, moonDir, moonRight, moonUp, ray,
                sunTrans, moonTrans, lightColor,
                lightIntensity, shadowStrength, sunAlt, moonAlt,
                moonPhase, elongationDeg, earthshine,
                warmth, night, deepNight, siderealAngleRad, moonlightActive);
        }

        /// <summary>Massa de ar ótica (fórmula empírica de Kasten &amp; Young, 1989).</summary>
        public static float AirMass(float sinAltitude)
        {
            float altDeg = Mathf.Asin(Mathf.Clamp(sinAltitude, -1f, 1f)) * Mathf.Rad2Deg;
            if (altDeg <= -2f) return 38f;
            float h = Mathf.Max(-1.5f, altDeg);
            float denom = Mathf.Max(0.015f, sinAltitude) + 0.50572f * Mathf.Pow(h + 6.07995f, -1.6364f);
            return Mathf.Clamp(1f / denom, 1f, 38f);
        }

        /// <summary>Transmitância espectral RGB simplificada de Rayleigh + aerossóis conforme a massa de ar.</summary>
        public static Color AtmosphericTransmittance(float sinAltitude, bool isMoon)
        {
            float m = AirMass(sinAltitude);
            // Coeficientes ópticos por massa de ar (azul extingue muito mais rápido que vermelho -> pôr do sol vermelho).
            float r = Mathf.Exp(-0.052f * (m - 1f));
            float g = Mathf.Exp(-0.135f * (m - 1f));
            float b = Mathf.Exp(-0.310f * (m - 1f));
            if (isMoon)
            {
                // Regolito lunar é cinza-neutro levemente quente; com adaptação escotópica humana percebemos leve tom frio no alto.
                r = Mathf.Lerp(r * 0.95f, r, 0.5f);
                g = Mathf.Lerp(g * 0.97f, g, 0.5f);
                b = Mathf.Lerp(b * 1.05f, b, 0.35f);
            }
            float peak = Mathf.Max(0.001f, Mathf.Max(r, Mathf.Max(g, b)));
            float brightness = Mathf.Clamp(Mathf.Pow(peak, 0.42f), 0.15f, 1f);
            return new Color(
                Mathf.Clamp01((r / peak) * brightness),
                Mathf.Clamp01((g / peak) * brightness),
                Mathf.Clamp01((b / peak) * brightness),
                1f);
        }

        static Vector3 EquatorialToWorld(float hourAngleRad, float declRad)
        {
            float sinD = Mathf.Sin(declRad);
            float cosD = Mathf.Cos(declRad);
            float sinH = Mathf.Sin(hourAngleRad);
            float cosH = Mathf.Cos(hourAngleRad);

            float up = SinLat * sinD + CosLat * cosD * cosH;
            float north = CosLat * sinD - SinLat * cosD * cosH;
            float east = -cosD * sinH;
            return ToWorld(east, up, north).normalized;
        }

        static Vector3 ToWorld(float east, float up, float north) =>
            NorthRotation * new Vector3(east, up, north);
    }
}
