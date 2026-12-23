using System;

namespace BugJoy;

/// <summary>Filtro One Euro: suaviza tremidas paradas sem atrasar movimentos rápidos.</summary>
internal sealed class OneEuro
{
    private double minCutoff, beta;
    private const double DCutoff = 1.0;
    private double x, dx;
    private bool init;

    internal OneEuro(double minCutoff, double beta) { this.minCutoff = minCutoff; this.beta = beta; }

    internal void Tune(double minCutoff, double beta) { this.minCutoff = minCutoff; this.beta = beta; }

    internal void Reset() => init = false;

    private static double Alpha(double cutoff, double dt)
    {
        double tau = 1.0 / (2 * Math.PI * cutoff);
        return 1.0 / (1.0 + tau / dt);
    }

    internal double Filter(double value, double dt)
    {
        if (dt <= 0) dt = 0.004;
        if (!init) { x = value; dx = 0; init = true; return value; }
        double rawDx = (value - x) / dt;
        dx += Alpha(DCutoff, dt) * (rawDx - dx);
        double cutoff = minCutoff + beta * Math.Abs(dx);
        x += Alpha(cutoff, dt) * (value - x);
        return x;
    }
}

internal static class StickMath
{
    /// <summary>Zona morta radial + saturação externa + anti-zona-morta + curva + sensibilidade.</summary>
    internal static void Shape(ref float x, ref float y, StickSettings s)
    {
        if (s.InvertX) x = -x;
        if (s.InvertY) y = -y;
        float mag = (float)Math.Sqrt(x * x + y * y);
        if (mag < 1e-5f) { x = y = 0; return; }
        float dz = Clamp01(s.Deadzone / 100f), outer = Math.Max(dz + 0.01f, Clamp01(s.Outer / 100f));
        float m = Clamp01((mag - dz) / (outer - dz));
        if (m <= 0) { x = y = 0; return; }
        m = Curve(m, s.Curve);
        m *= s.Sensitivity / 100f;
        float ad = Clamp01(s.AntiDeadzone / 100f);
        if (ad > 0) m = ad + (1 - ad) * m;
        m = Math.Min(1f, m);
        x = x / mag * m;
        y = y / mag * m;
        // Mantém o quadrado do Xbox alcançável nas diagonais.
        x = Math.Max(-1, Math.Min(1, x * 1.0f));
        y = Math.Max(-1, Math.Min(1, y * 1.0f));
    }

    internal static float Curve(float m, string curve) => curve switch
    {
        "suave" => m * m * (3 - 2 * m) * 0.5f + m * m * 0.5f, // começo lento, fim cheio
        "agressiva" => (float)Math.Sqrt(m),
        "precisa" => m * m * m * 0.6f + m * 0.4f,
        _ => m,
    };

    internal static float Trigger(float v, TriggerSettings s)
    {
        float dz = Clamp01(s.Deadzone / 100f), max = Math.Max(dz + 0.01f, Clamp01(s.Max / 100f));
        float t = Clamp01((v - dz) / (max - dz));
        if (s.Instant) return t > 0 ? 1 : 0;
        return t;
    }

    internal static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
    internal static float Clamp(float v) => v < -1 ? -1 : v > 1 ? 1 : v;
}

/// <summary>
/// Volante por movimento: estima o giro do controle em torno do eixo "frente" (como um volante),
/// fundindo acelerômetro (referência absoluta) com giroscópio (suave e rápido). Funciona com o
/// controle deitado, inclinado ou em pé, porque o eixo é recalculado na centralização.
/// </summary>
internal sealed class WheelFusion
{
    private double uy = 1, uz;             // "para cima" na centralização (coordenadas do controle)
    private double angle;                  // graus, positivo = esquerda (anti-horário visto pelo jogador)
    private double gyroSign = 1, corr;     // detecta automaticamente o sinal do giroscópio
    private double lastAccAngle;
    private bool calibrated, haveLast;
    private readonly OneEuro filter = new(1.0, 0.02);
    internal double Output { get; private set; }      // -1..1, positivo = direita
    internal double AngleDeg => -angle;                // positivo = direita
    internal double FilteredDeg { get; private set; }
    internal bool AtEdge { get; private set; }

    internal void Calibrate(float[] accel)
    {
        double ax = accel[0], ay = accel[1], az = accel[2];
        double n = Math.Sqrt(ay * ay + az * az);
        if (n < 2.5) { uy = 1; uz = 0; } // fallback: deitado
        else { uy = ay / n; uz = az / n; }
        angle = 0; haveLast = false; filter.Reset();
        calibrated = true;
    }

    internal bool Calibrated => calibrated;

    internal double Update(float[] accel, float[] gyroDeg, bool hasGyro, double dt, WheelSettings s)
    {
        if (!calibrated) Calibrate(accel);
        // Ângulo absoluto pelo acelerômetro, no plano perpendicular ao eixo "frente".
        double proj = accel[1] * uy + accel[2] * uz;
        double accAngle = Math.Atan2(accel[0], proj) * 180 / Math.PI;

        if (hasGyro && s.UseGyro && gyroDeg != null)
        {
            // Eixo do volante n = X × up.
            double nY = -uz, nZ = uy;
            double w = gyroDeg[1] * nY + gyroDeg[2] * nZ; // graus/s
            if (haveLast)
            {
                double dAcc = Wrap(accAngle - lastAccAngle);
                if (Math.Abs(w) > 25 && Math.Abs(dAcc) > 0.05)
                {
                    corr = corr * 0.995 + Math.Sign(w * dAcc);
                    if (Math.Abs(corr) > 8) gyroSign = Math.Sign(corr);
                }
            }
            double predicted = angle + gyroSign * w * dt;
            double accel3 = Math.Sqrt(accel[0] * accel[0] + accel[1] * accel[1] + accel[2] * accel[2]);
            // Confia menos no acelerômetro quando há trancos (|a| longe de 1 g).
            double shake = Math.Abs(accel3 - 9.80665) / 9.80665;
            double k = shake > 0.35 ? 0.002 : 0.02;
            angle = predicted + Wrap(accAngle - predicted) * k;
        }
        else angle = accAngle;
        angle = Wrap(angle);
        lastAccAngle = accAngle; haveLast = true;

        // Suavização adaptativa (One Euro): parado = firme; movimento rápido = sem atraso.
        double smooth = Math.Max(0, Math.Min(100, s.Smoothing)) / 100.0;
        double minCutoff = 6.0 * Math.Pow(1 - smooth, 2) + 0.25;
        filter.Tune(minCutoff, 0.004 + 0.03 * (1 - smooth));
        double deg = filter.Filter(-angle, dt);
        if (s.Invert) deg = -deg;
        FilteredDeg = deg;

        double range = Math.Max(10, s.Range), dz = Math.Max(0, Math.Min(range - 1, s.Deadzone));
        double m = Math.Max(0, (Math.Abs(deg) - dz) / (range - dz));
        m = Math.Min(1, m);
        AtEdge = m >= 0.999;
        if (m > 0)
        {
            m = Math.Pow(m, Math.Max(0.5, Math.Min(2.5, s.Linearity / 100.0)));
            double ad = Math.Max(0, Math.Min(0.6, s.AntiDeadzone / 100.0));
            m = ad + (1 - ad) * m;
        }
        Output = Math.Sign(deg) * Math.Min(1, m);
        return Output;
    }

    private static double Wrap(double a)
    {
        while (a > 180) a -= 360;
        while (a < -180) a += 360;
        return a;
    }
}
