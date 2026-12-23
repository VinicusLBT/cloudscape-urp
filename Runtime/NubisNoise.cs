using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Cloudscape.URP
{
    /// <summary>
    /// Ruídos que se repetem sem emenda para as nuvens volumétricas, no arranjo descrito pela Guerrilla (SIGGRAPH 2015):
    /// 3D 128³ (Perlin-Worley + 3 Worley), 3D 32³ (3 Worley), rotacional 2D 128² e um mapa de nuvens 2D.
    /// Implementação própria em CPU, gerada uma vez por sessão numa thread de fundo.
    /// </summary>
    internal static class NubisNoise
    {
        public const int BaseSize = 128, DetailSize = 32, CurlSize = 128, WeatherSize = 512;

        public sealed class Data
        {
            public Color32[][] BaseMips, DetailMips;
            public Color32[] Curl, Weather;
        }

        // Deixa margem para a renderização enquanto o céu é preparado.
        static readonly ParallelOptions Workers = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2)
        };

        public static Task<Data> GenerateAsync(int seed) => Task.Run(() => Generate(seed));

        static Data Generate(int seed)
        {
            var data = new Data();
            data.BaseMips = Mips(BaseVolume(seed), BaseSize);
            data.DetailMips = Mips(DetailVolume(seed + 17), DetailSize);
            data.Curl = CurlMap(seed + 31);
            data.Weather = WeatherMap(seed + 47);
            return data;
        }

        // ---------- ruídos periódicos ----------

        sealed class Perlin3
        {
            readonly int[] _perm = new int[512];
            static readonly Vector3[] Gradients =
            {
                new(1,1,0), new(-1,1,0), new(1,-1,0), new(-1,-1,0), new(1,0,1), new(-1,0,1),
                new(1,0,-1), new(-1,0,-1), new(0,1,1), new(0,-1,1), new(0,1,-1), new(0,-1,-1),
                new(1,1,0), new(0,-1,1), new(-1,1,0), new(0,-1,-1)
            };

            public Perlin3(int seed)
            {
                var rng = new System.Random(seed);
                var p = new int[256];
                for (int i = 0; i < 256; i++) p[i] = i;
                for (int i = 255; i > 0; i--) { int j = rng.Next(i + 1); (p[i], p[j]) = (p[j], p[i]); }
                for (int i = 0; i < 512; i++) _perm[i] = p[i & 255];
            }

            static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

            float Grad(int x, int y, int z, int period, float fx, float fy, float fz)
            {
                // Sample usa coordenadas normalizadas, e só o último canto cruza a borda.
                if (x == period) x = 0;
                if (y == period) y = 0;
                if (z == period) z = 0;
                var g = Gradients[_perm[_perm[_perm[x] + y] + z] & 15];
                return g.x * fx + g.y * fy + g.z * fz;
            }

            /// <summary>Gradiente periódico em [0,1]; u,v,w em [0,1) e "period" células por lado.</summary>
            public float Sample(float u, float v, float w, int period)
            {
                float x = u * period, y = v * period, z = w * period;
                int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y), z0 = Mathf.FloorToInt(z);
                float fx = x - x0, fy = y - y0, fz = z - z0;
                float sx = Fade(fx), sy = Fade(fy), sz = Fade(fz);
                float a = Mathf.Lerp(Grad(x0, y0, z0, period, fx, fy, fz), Grad(x0 + 1, y0, z0, period, fx - 1, fy, fz), sx);
                float b = Mathf.Lerp(Grad(x0, y0 + 1, z0, period, fx, fy - 1, fz), Grad(x0 + 1, y0 + 1, z0, period, fx - 1, fy - 1, fz), sx);
                float c = Mathf.Lerp(Grad(x0, y0, z0 + 1, period, fx, fy, fz - 1), Grad(x0 + 1, y0, z0 + 1, period, fx - 1, fy, fz - 1), sx);
                float d = Mathf.Lerp(Grad(x0, y0 + 1, z0 + 1, period, fx, fy - 1, fz - 1), Grad(x0 + 1, y0 + 1, z0 + 1, period, fx - 1, fy - 1, fz - 1), sx);
                return Mathf.Clamp01(0.5f + 0.5f * Mathf.Lerp(Mathf.Lerp(a, b, sy), Mathf.Lerp(c, d, sy), sz) * 1.15f);
            }

            public float Fbm(float u, float v, float w, int period, int octaves)
            {
                float sum = 0f, amp = 0.5f, norm = 0f;
                for (int o = 0; o < octaves; o++)
                {
                    sum += Sample(u, v, w, period << o) * amp;
                    norm += amp;
                    amp *= 0.5f;
                }
                return sum / norm;
            }
        }

        /// <summary>Worley periódico (F1) invertido: 1 perto dos pontos, "bolhas" encostadas umas nas outras.</summary>
        sealed class Worley3
        {
            readonly int _cells;
            readonly Vector3[] _points;

            public Worley3(int cells, int seed)
            {
                _cells = cells;
                _points = new Vector3[cells * cells * cells];
                var rng = new System.Random(seed * 7919 + cells);
                for (int i = 0; i < _points.Length; i++)
                    _points[i] = new Vector3((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble());
            }

            public float Sample(float u, float v, float w)
            {
                float x = u * _cells, y = v * _cells, z = w * _cells;
                int cx = Mathf.FloorToInt(x), cy = Mathf.FloorToInt(y), cz = Mathf.FloorToInt(z);
                // Distâncias maiores que uma célula já produzem zero.
                float best = 1f;
                for (int iz = cz - 1; iz <= cz + 1; iz++)
                {
                    int slice = Mod(iz, _cells) * _cells;
                    for (int iy = cy - 1; iy <= cy + 1; iy++)
                    {
                        int row = (slice + Mod(iy, _cells)) * _cells;
                        for (int ix = cx - 1; ix <= cx + 1; ix++)
                        {
                            int column = ix < 0 ? _cells - 1 : ix == _cells ? 0 : ix;
                            var p = _points[row + column];
                            float ox = ix + p.x - x, oy = iy + p.y - y, oz = iz + p.z - z;
                            float d = ox * ox + oy * oy + oz * oz;
                            if (d < best) best = d;
                        }
                    }
                }
                return Mathf.Clamp01(1f - Mathf.Sqrt(best));
            }
        }

        static int Mod(int a, int m) { int r = a % m; return r < 0 ? r + m : r; }

        static float Remap(float v, float a, float b, float c, float d) => c + (v - a) / (b - a) * (d - c);

        // Remap com o intervalo (b - a) informado já protegido contra zero.
        static float Remap(float v, float a, float b, float c, float d, float span) => c + (v - a) / span * (d - c);

        // ---------- volumes ----------

        static Color32[] BaseVolume(int seed)
        {
            const int n = BaseSize;
            var perlin = new Perlin3(seed);
            var w4 = new Worley3(4, seed); var w8 = new Worley3(8, seed); var w16 = new Worley3(16, seed);
            var w32 = new Worley3(32, seed); var w64 = new Worley3(64, seed);
            int count = n * n * n;
            var cr = new float[count]; var cg = new float[count]; var cb = new float[count]; var ca = new float[count];
            Parallel.For(0, n, Workers, z =>
            {
                float w = (z + 0.5f) / n;
                for (int y = 0; y < n; y++)
                {
                    float v = (y + 0.5f) / n;
                    for (int x = 0; x < n; x++)
                    {
                        float u = (x + 0.5f) / n;
                        float a4 = w4.Sample(u, v, w), a8 = w8.Sample(u, v, w), a16 = w16.Sample(u, v, w);
                        float a32 = w32.Sample(u, v, w), a64 = w64.Sample(u, v, w);
                        float worleyLow = a4 * 0.625f + a8 * 0.25f + a16 * 0.125f;
                        // 2017: Perlin-Worley = remap(perlin, 1 - worley, 1, 0, 1).
                        // Sem saturar: o histograma é igualado logo abaixo, e a parte abaixo de zero
                        // precisa continuar ordenada pelo próprio valor (ver Equalize).
                        float p = Remap(perlin.Fbm(u, v, w, 4, 3), 0.18f, 0.82f, 0f, 1f);
                        float pw = Remap(p, 1f - worleyLow, 1f, 0f, 1f, Mathf.Max(worleyLow, 0.02f));
                        float g = a8 * 0.625f + a16 * 0.25f + a32 * 0.125f;
                        float b = a16 * 0.625f + a32 * 0.25f + a64 * 0.125f;
                        float aa = a32 * 0.75f + a64 * 0.25f;
                        int i = (z * n + y) * n + x;
                        cr[i] = pw; cg[i] = g; cb[i] = b; ca[i] = aa;
                    }
                }
            });
            // Adaptação: histograma igualado em cada canal. Sem isso o Perlin-Worley fica quase todo perto de zero
            // e a erosão pelo perfil dimensional (2022) apaga as nuvens.
            EqualizeChannels(cr, cg, cb, ca);
            var voxels = new Color32[count];
            for (int i = 0; i < count; i++) voxels[i] = new Color32(Byte(cr[i]), Byte(cg[i]), Byte(cb[i]), Byte(ca[i]));
            return voxels;
        }

        static Color32[] DetailVolume(int seed)
        {
            const int n = DetailSize;
            var w2 = new Worley3(2, seed); var w4 = new Worley3(4, seed); var w8 = new Worley3(8, seed); var w16 = new Worley3(16, seed);
            int count = n * n * n;
            var cr = new float[count]; var cg = new float[count]; var cb = new float[count];
            Parallel.For(0, n, Workers, z =>
            {
                float w = (z + 0.5f) / n;
                for (int y = 0; y < n; y++)
                {
                    float v = (y + 0.5f) / n;
                    for (int x = 0; x < n; x++)
                    {
                        float u = (x + 0.5f) / n;
                        float a2 = w2.Sample(u, v, w), a4 = w4.Sample(u, v, w), a8 = w8.Sample(u, v, w), a16 = w16.Sample(u, v, w);
                        int i = (z * n + y) * n + x;
                        cr[i] = a2 * 0.625f + a4 * 0.25f + a8 * 0.125f;
                        cg[i] = a4 * 0.625f + a8 * 0.25f + a16 * 0.125f;
                        cb[i] = a8 * 0.75f + a16 * 0.25f;
                    }
                }
            });
            Equalize(cr); Equalize(cg); Equalize(cb);
            var voxels = new Color32[count];
            for (int i = 0; i < count; i++) voxels[i] = new Color32(Byte(cr[i]), Byte(cg[i]), Byte(cb[i]), 255);
            return voxels;
        }

        // Média 2×2×2 por nível: o shader escolhe o mip pela distância (2023).
        static Color32[][] Mips(Color32[] top, int size)
        {
            int levels = 1 + (int)Math.Log(size, 2);
            var result = new Color32[levels][];
            result[0] = top;
            for (int l = 1; l < levels; l++)
            {
                int s = size >> l, ps = s * 2;
                var src = result[l - 1];
                var dst = new Color32[s * s * s];
                for (int z = 0; z < s; z++)
                for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    int r = 0, g = 0, b = 0, a = 0;
                    for (int k = 0; k < 8; k++)
                    {
                        var c = src[((2 * z + (k >> 2)) * ps + 2 * y + ((k >> 1) & 1)) * ps + 2 * x + (k & 1)];
                        r += c.r; g += c.g; b += c.b; a += c.a;
                    }
                    dst[(z * s + y) * s + x] = new Color32((byte)(r >> 3), (byte)(g >> 3), (byte)(b >> 3), (byte)(a >> 3));
                }
                result[l] = dst;
            }
            return result;
        }

        static Color32[] CurlMap(int seed)
        {
            const int n = CurlSize;
            var perlin = new Perlin3(seed);
            var psi = new float[n * n];
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                psi[y * n + x] = perlin.Fbm((x + 0.5f) / n, (y + 0.5f) / n, 0.37f, 4, 3);
            var curl = new Vector2[n * n];
            float max = 1e-5f;
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = psi[y * n + Mod(x + 1, n)] - psi[y * n + Mod(x - 1, n)];
                float dy = psi[Mod(y + 1, n) * n + x] - psi[Mod(y - 1, n) * n + x];
                curl[y * n + x] = new Vector2(dy, -dx);
                max = Mathf.Max(max, Mathf.Abs(dy), Mathf.Abs(dx));
            }
            var pixels = new Color32[n * n];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(Byte(0.5f + 0.5f * curl[i].x / max), Byte(0.5f + 0.5f * curl[i].y / max), 128, 255);
            return pixels;
        }

        // Mapa de nuvens (2017): ruído baixo para as massas de ar, Perlin-Worley para ilhas de cúmulos (R),
        // Perlin para nuvens contínuas (A) e ruídos baixos para o tipo da base (G) e do topo (B).
        static Color32[] WeatherMap(int seed)
        {
            const int n = WeatherSize;
            var perlin = new Perlin3(seed);
            var perlinB = new Perlin3(seed + 5);
            var worley = new Worley3(10, seed);
            var worleyFine = new Worley3(22, seed + 3);
            var r = new float[n * n]; var g = new float[n * n]; var b = new float[n * n]; var a = new float[n * n];
            Parallel.For(0, n, Workers, y =>
            {
                float v = (y + 0.5f) / n;
                for (int x = 0; x < n; x++)
                {
                    float u = (x + 0.5f) / n;
                    float masses = perlin.Fbm(u, v, 0.11f, 2, 3);
                    float footprint = perlin.Fbm(u, v, 0.61f, 8, 3);
                    float cells = worley.Sample(u, v, 0.27f) * 0.7f + worleyFine.Sample(u, v, 0.53f) * 0.3f;
                    // Sem saturar, pelo mesmo motivo do Perlin-Worley: o histograma é igualado depois.
                    float islands = Remap(footprint, 1f - cells, 1f, 0f, 1f, Mathf.Max(cells, 0.02f));
                    int i = y * n + x;
                    r[i] = islands * (0.45f + 0.75f * masses);
                    a[i] = perlin.Fbm(u, v, 0.83f, 6, 4) * (0.55f + 0.6f * masses);
                    g[i] = perlinB.Fbm(u, v, 0.21f, 3, 2);
                    b[i] = Mathf.Lerp(g[i], perlinB.Fbm(u, v, 0.71f, 4, 2), 0.55f);
                }
            });
            // Histograma igualado: a cobertura global do clima vira, direto, a fração do céu com nuvem.
            EqualizeChannels(r, a, g, b);
            var pixels = new Color32[n * n];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(Byte(r[i]), Byte(g[i]), Byte(b[i]), Byte(a[i]));
            return pixels;
        }

        // Os canais são independentes. Cada ordenação preserva os empates.
        static void EqualizeChannels(float[] r, float[] g, float[] b, float[] a)
        {
            Parallel.Invoke(Workers, () => Equalize(r), () => Equalize(g),
                () => Equalize(b), () => Equalize(a));
        }

        // Valores iguais recebem a mesma posição média. Antes cada empate ficava com a posição em que a
        // ordenação o deixava, que segue o índice da textura: isso desenhava emendas retas no mundo
        // (a faixa vertical clara nas nuvens) e quebrava a repetição sem emenda dos ruídos periódicos.
        static void Equalize(float[] values)
        {
            var order = new int[values.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            var keys = (float[])values.Clone();
            Array.Sort(keys, order);
            float scale = 1f / Mathf.Max(1, values.Length - 1);
            for (int start = 0; start < order.Length;)
            {
                int end = start + 1;
                while (end < order.Length && keys[end] == keys[start]) end++;
                float value = 0.5f * (start + end - 1) * scale;
                for (int k = start; k < end; k++) values[order[k]] = value;
                start = end;
            }
        }

        static byte Byte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
    }
}
