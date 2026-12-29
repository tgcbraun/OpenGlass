using System.Diagnostics;

// OpenGlass 0.3.3. Optional local counters only. No images, session identifiers
// or file I/O on the capture or paint paths. All durations use the same clock.
sealed class DirectMetrics(int fps)
{
    internal sealed class Samples
    {
        readonly double[] values=new double[4096];
        int next, count;
        public void Add(long start,long end)
        {
            values[next]=Stopwatch.GetElapsedTime(start,end).TotalMilliseconds;
            next=(next+1)%values.Length;
            count=Math.Min(count+1,values.Length);
        }

        public object Summary()
        {
            var data=values[..count];
            Array.Sort(data);
            double? At(double p) => count==0 ? null : Math.Round(data[(int)Math.Ceiling(count*p)-1],3);
            return new {count,median=At(.5),p95=At(.95),p99=At(.99),worst=At(1)};
        }
    }

    readonly object gate=new();
    readonly long started=Stopwatch.GetTimestamp();
    readonly Samples copy=new(), gaps=new();
    long first, last, accepted, bytes, published, requests, timeouts, overwritten;
    readonly int[] sequences=new int[1+CaptureChannel.SlotCount];
    int rateChanges;

    internal void ChangeRate(int rate)
    {
        lock(gate) { fps=rate; rateChanges++; }
    }

    internal void Request(bool timedOut)
    {
        lock(gate) { requests++; if (timedOut) timeouts++; }
    }

    // Count completed increments even when a selection change discards a slot.
    // A Direct host creates its own zero-initialized mapping.
    internal void Published(int current,int slot=0)
    {
        ref int sequence=ref sequences[slot];
        if ((current&1)!=0 || current==sequence) return;
        lock(gate)
        {
            published+=unchecked((uint)(current-sequence))/2;
            sequence=current;
        }
    }

    internal void Accept(long start,int size)
    {
        long now=Stopwatch.GetTimestamp();
        lock(gate)
        {
            if (accepted++==0) first=now;
            else gaps.Add(last,now);
            last=now;
            bytes+=size;
            copy.Add(start,now);
        }
    }

    internal void Overwrite() => Interlocked.Increment(ref overwritten);

    static double? Rate(long count,long first,long last) => last<=first ? null :
        Math.Round((count-1)/Stopwatch.GetElapsedTime(first,last).TotalSeconds,3);

    internal object Snapshot()
    {
        lock(gate) return new {fps, intervalMs=1000/fps, rateChanges, elapsedSeconds=Stopwatch.GetElapsedTime(started).TotalSeconds,
            requests, timeouts, published, accepted, bytes,
            overwritten=Interlocked.Read(ref overwritten), acceptedPerSecond=Rate(accepted,first,last),
            readAndConvertMs=copy.Summary(), acceptGapMs=gaps.Summary()};
    }

    // STA only. Each duplicate window has a separate paint history. Frame
    // timestamps travel with the bitmap and survive verified ID changes.
    internal sealed class Window
    {
        Samples gaps=new(), draw=new(), queue=new(), total=new();
        long previous, first, last, fresh, repeats;
        internal long Fresh => fresh;
        internal void Reset()
        {
            gaps=new(); draw=new(); queue=new(); total=new();
            first=last=fresh=repeats=0;
        }

        internal void Paint(long read,long offered,long start)
        {
            if (read==0) return;
            if (previous==read) { repeats++; return; }
            previous=read;
            long now=Stopwatch.GetTimestamp();
            if (fresh++==0) first=now;
            else gaps.Add(last,now);
            last=now;
            draw.Add(start,now);
            queue.Add(offered,start);
            total.Add(read,now);
        }

        internal object Snapshot() => new { fresh, repeats, freshPerSecond=Rate(fresh,first,last),
            gapMs=gaps.Summary(), queueMs=queue.Summary(), drawMs=draw.Summary(), readToDrawMs=total.Summary() };
    }
}
