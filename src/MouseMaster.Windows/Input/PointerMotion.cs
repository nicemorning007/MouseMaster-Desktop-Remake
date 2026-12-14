using System;
using System.Diagnostics;
using System.Threading;

using MouseMaster.Windows.Configuration;
using MouseMaster.Windows.Interop;

namespace MouseMaster.Windows.Input;

internal enum MotionSpeed { Normal, Slow, Fast, Precision }

// The input thread handles taps. A sleeping worker owns continuous motion and fractional pixels.
internal sealed class PointerMotion : IDisposable
{
    private readonly AutoResetEvent changed = new(false);
    private readonly Thread worker;
    private readonly object gate = new();
    private volatile bool stopping;
    private Movement movement;
    private readonly record struct Velocity(double Initial, double Maximum, double Acceleration, bool Smooth = false)
    {
        public double At(double elapsed)
        {
            if (Initial >= Maximum) return Maximum;
            if (!Smooth) return Math.Min(Maximum, Initial + Acceleration * elapsed);
            double range = Maximum - Initial;
            double t = Math.Min(1, elapsed * Acceleration / range);
            // MouseMaster's default pointer easing (Easing.Smootherstep).
            return Initial + range * t * t * t * (t * (6 * t - 15) + 10);
        }

        // Carry the current velocity into the new curve when a modifier changes mid-move.
        public double ElapsedAt(double speed)
        {
            if (Initial >= Maximum || speed <= Initial) return 0;
            double duration = (Maximum - Initial) / Acceleration;
            if (speed >= Maximum) return duration;
            if (!Smooth) return (speed - Initial) / Acceleration;
            double low = 0, high = duration;
            for (int i = 0; i < 20; i++)
            {
                double mid = (low + high) / 2;
                if (At(mid) < speed) low = mid;
                else high = mid;
            }
            return (low + high) / 2;
        }
    }

    // Pointer speeds are pixels/s. Wheel speeds use Windows delta units (120 per detent).
    private const int WheelDelta = 120;
    private readonly record struct Movement(int X, int Y, bool Scroll, bool Precision, Velocity Curve);

    private static Velocity CurveFor(MotionSpeed speed, bool scroll, Preferences p) => (speed, scroll) switch
    {
        (MotionSpeed.Slow, false) => new(150, 230, 1050, Smooth: true),
        (MotionSpeed.Fast, false) => new(350, 4500, 5000, Smooth: true),
        (MotionSpeed.Precision, false) => new(35, 55, p.Acceleration),
        (MotionSpeed.Normal, false) => new(p.InitialSpeed, p.MaxSpeed, p.Acceleration),
        (MotionSpeed.Slow, true) => new(1500, 200, 500),
        (MotionSpeed.Fast, true) => new(1500, 10000, 10000),
        (MotionSpeed.Precision, true) => new(50, 50, 0),
        _ => new(p.ScrollSpeed * WheelDelta, p.ScrollSpeed * WheelDelta, 0)
    };

    public PointerMotion()
    {
        worker = new Thread(Run) { IsBackground = true, Name = "Pointer motion" };
        worker.Start();
    }

    public void Move(int x, int y, MotionSpeed speed, bool scroll, Preferences preferences)
    {
        lock (gate)
        {
            var next = new Movement(x, y, scroll, speed == MotionSpeed.Precision, CurveFor(speed, scroll, preferences));
            if (next == movement) return;
            // Make a short tap effective even if key-up arrives before the worker wakes.
            if (movement.X != x || movement.Y != y || movement.Scroll != scroll)
            {
                if (scroll)
                {
                    if (x != 0) Native.Mouse(0x1000, x * WheelDelta);
                    if (y != 0) Native.Mouse(0x0800, -y * WheelDelta);
                }
                else if (x != 0 || y != 0) MovePixels(x, y);
            }
            movement = next;
            changed.Set();
        }
    }

    private static void MovePixels(int dx, int dy)
    {
        if (Native.GetCursorPos(out var cursor))
            Native.SetCursorPos(cursor.X + dx, cursor.Y + dy);
    }

    public void Stop()
    {
        lock (gate)
        {
            if (movement == default) return;
            movement = default;
            changed.Set();
        }
    }

    private void Run()
    {
        using var tick = new AutoResetEvent(false);
        using var timer = Native.CreateWaitableTimerExW(0, 0, 2, 0x1F0003);
        if (!timer.IsInvalid) tick.SafeWaitHandle = timer;
        WaitHandle[] signals = [changed, tick];
        bool ticking = false;
        Movement previous = default;
        long last = 0;
        double elapsed = 0, remainderX = 0, remainderY = 0;
        while (!stopping)
        {
            if (ticking) WaitHandle.WaitAny(signals);
            else changed.WaitOne(previous == default ? Timeout.Infinite : 8);
            lock (gate)
            {
                var current = movement;
                if (current.X == 0 && current.Y == 0)
                {
                    if (ticking) Native.CancelWaitableTimer(timer);
                    ticking = false;
                    previous = default;
                    continue;
                }
                long now = Stopwatch.GetTimestamp();
                if (previous == default && !timer.IsInvalid)
                {
                    long due = -80000;
                    ticking = Native.SetWaitableTimer(timer, ref due, 8, 0, 0, false);
                }
                bool starting = previous == default || previous.Scroll != current.Scroll ||
                    previous.Precision != current.Precision;
                double dt = starting ? 0 : Math.Min(Stopwatch.GetElapsedTime(last, now).TotalSeconds, .04);
                last = now;
                if (starting || current.X != previous.X || current.Y != previous.Y)
                {
                    elapsed = remainderX = remainderY = 0;
                }
                else if (previous.Curve != current.Curve)
                {
                    elapsed = current.Curve.ElapsedAt(previous.Curve.At(elapsed));
                    remainderX = remainderY = 0;
                }
                previous = current;
                double distance = dt * current.Curve.At(elapsed);
                if (current.Scroll) distance /= WheelDelta;
                elapsed += dt;
                if (current.X != 0 && current.Y != 0) distance /= Math.Sqrt(2);
                remainderX += distance * current.X;
                remainderY += distance * current.Y;
                int dx = (int)remainderX, dy = (int)remainderY;
                remainderX -= dx;
                remainderY -= dy;
                if (dx == 0 && dy == 0) continue;
                if (current.Scroll)
                {
                    if (dx != 0) Native.Mouse(0x1000, dx * WheelDelta);
                    if (dy != 0) Native.Mouse(0x0800, -dy * WheelDelta);
                }
                else MovePixels(dx, dy);
            }
        }
    }

    public void Dispose()
    {
        stopping = true;
        changed.Set();
        worker.Join();
        changed.Dispose();
    }
}
