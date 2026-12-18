using Endpoint=Donner.Panel.AudioEndpointFormats.Endpoint;

namespace Donner.Panel;

internal static class RateVerification
{
    internal static string Label(Endpoint endpoint)=>endpoint.Capture?"Windows 录音":"Windows 播放";
    internal static bool Matches(Endpoint endpoint,uint rate)=>endpoint.DefaultRate==rate&&endpoint.EngineRate==rate;
    internal static void RequirePair(Endpoint[] endpoints)
    {
        if(endpoints.Length!=2||endpoints.Count(x=>x.Capture)!=1)
            throw new IOException("请确认 Windows 已启用一组 Livejack 录音和播放设备。");
    }
    // The driver briefly withdraws its Windows endpoints when the hardware clock changes.
    internal static async Task<Endpoint[]> ReadPairAsync(Endpoint[] expected,Action checkDevice,Func<Task<Endpoint[]>> read)
    {
        var deadline=Environment.TickCount64+5000;
        while(true)
        {
            checkDevice();
            Endpoint[] current;
            try{current=await read();}
            catch(System.Runtime.InteropServices.COMException) when(Environment.TickCount64<deadline)
            {current=[];}
            checkDevice();
            if(current.Length>2||current.Any(x=>!expected.Any(t=>t.Id==x.Id&&t.Capture==x.Capture)))
                throw new IOException("Windows 音频设备已变化，请重试。");
            if(current.Length==2)
            {
                RequirePair(current);
                return current;
            }
            if(Environment.TickCount64>=deadline)throw new IOException("等待 Livejack 录音和播放设备恢复超时。");
            await Task.Delay(150);
        }
    }
    internal static async Task<bool> ApplyWindowsAsync(Endpoint[] targets,uint rate,Action checkDevice,
        Func<Task<Endpoint[]>> read,Func<string,uint,Task<string>> write,List<string> issues)
    {
        bool changed=false;
        foreach(var target in targets)
        {
            // An earlier write can also change the other endpoint. Check again before requesting elevation.
            var current=await ReadPairAsync(targets,checkDevice,read);
            var endpoint=current.Single(x=>x.Id==target.Id&&x.Capture==target.Capture);
            if(Matches(endpoint,rate))continue;
            var result=await write(endpoint.Id,rate);
            if(result.StartsWith("Windows 设置失败",StringComparison.Ordinal))
                issues.Add(Label(endpoint)+" · "+result);
            else changed=true;
        }
        return changed;
    }
    internal static IEnumerable<string> Differences(Endpoint[] targets,Endpoint[] actual,uint rate)
    {
        foreach(var target in targets)
        {
            var match=actual.SingleOrDefault(x=>x.Id==target.Id&&x.Capture==target.Capture);
            if(match is null)yield return Label(target)+"已断开";
            else if(!Matches(match,rate))
                yield return $"{Label(target)}默认 {match.DefaultRate} Hz，引擎 {match.EngineRate} Hz";
        }
    }
}
