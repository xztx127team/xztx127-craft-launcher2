using System.Drawing;
using XCL2.App.Services;

long mib = CaptureMemoryBudget.MiB;
foreach (var size in new[] { new Size(1920, 1080), new Size(3840, 2160), new Size(7680, 4320) })
{
    long frame = CaptureMemoryBudget.BgraBytes(size);
    int pending = CaptureMemoryBudget.PendingVideoFrames(frame);
    int oldPending = (int)Math.Clamp((2048 * mib) / (2 * frame), 4, 96);
    int working = pending + 2;
    long preferred = 16 * mib + (4 + working) * frame, compact = preferred - frame;
    Validate(CaptureMemoryBudget.PlanVideo(size, size, preferred, false).PoolFrames == 2);
    var single = CaptureMemoryBudget.PlanVideo(size, size, compact, false);
    Validate(single.PoolFrames == 1 && single.Output == size && single.EstimatedBytes == compact);
    long near = 16 * mib + 7 * frame;
    var retained = CaptureMemoryBudget.PlanVideo(size, size, near, false);
    Validate(retained.Output == size && retained.PendingFrames == 2);
    long constrained = near - frame;
    var reduced = CaptureMemoryBudget.PlanVideo(size, size, constrained, true);
    Validate(reduced.PoolFrames == 1 && reduced.Output.Width < size.Width && reduced.EstimatedBytes <= constrained);
    Validate(reduced.Output.Width % 2 == 0 && reduced.Output.Height % 2 == 0);
    ExpectFailure(() => CaptureMemoryBudget.PlanVideo(size, size, constrained, false));
    ExpectFailure(() => CaptureMemoryBudget.PlanVideo(size, size, 8 * mib, true));
    Console.WriteLine($"{size.Width}x{size.Height} at 2048 MiB threshold: pending distinct changing BGRA {oldPending} -> {pending}, payload {(oldPending * frame / (double)mib):F2} -> {(pending * frame / (double)mib):F2} MiB. Adaptive output at {constrained/mib} MiB: {reduced.Output.Width}x{reduced.Output.Height}.");
}
ExpectFailure(() => CaptureMemoryBudget.BgraBytes(new Size(int.MaxValue, int.MaxValue)));

using (var pool = new CaptureFrameBuffers(2600))
{
    var first = new CapturePixelBuffer(pool, 1100);
    Validate(first.Bytes.Length == 1100);
    var original = first.Bytes;
    var consumer = first.Retain();
    first.Dispose();
    using (var other = new CapturePixelBuffer(pool, 1200))
    {
        Validate(!ReferenceEquals(other.Bytes, original));
        ExpectFailure(() => new CapturePixelBuffer(pool, 400));
    }
    consumer.Dispose();
    using (var recycled = new CapturePixelBuffer(pool, 1100))
        Validate(ReferenceEquals(recycled.Bytes, original));
    pool.Trim();
    using var resized = new CapturePixelBuffer(pool, 1300);
    Validate(resized.Bytes.Length == 1300 && !ReferenceEquals(resized.Bytes, original));
}
using (var pool = new CaptureFrameBuffers(4096))
using (var ledger = new CaptureSampleLedger())
{
    CapturePixelBuffer? last = null;
    int fresh = 0;
    for (int i = 0; i < 200; i++)
    {
        if (last == null || ledger.Occupancy.Images < 3)
        {
            last?.Dispose();
            last = new CapturePixelBuffer(pool, 512);
            fresh++;
        }
        ledger.Add(i, last);
        if (i >= 8) ledger.Release(i - 8);
        Validate(ledger.Occupancy.Images <= 3);
    }
    last?.Dispose();
    Validate(fresh > 40);
    Console.WriteLine($"Simulated eight-sample encoder lookahead: {fresh} new pictures in 200 requests, never more than three distinct pending images.");
}
Console.WriteLine("PASS: frame budget, exact array length, delayed ownership, cap enforcement, reuse, resize, and refusal of unsafe allocations.");
static void Validate(bool result) { if (!result) throw new Exception("Capture budget invariant failed."); }
static void ExpectFailure(Action run)
{
    try { run(); } catch (InvalidOperationException) { return; }
    throw new Exception("Expected an allocation to be rejected.");
}
