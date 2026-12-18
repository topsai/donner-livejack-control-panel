using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using Donner.Core;
using Endpoint=Donner.Panel.AudioEndpointFormats.Endpoint;

namespace Donner.Panel;

public partial class MainWindow
{
    private async void SyncRateClick(object sender,RoutedEventArgs e)
    {
        if(RateCombo.SelectedItem is not RateOption selected||busy||closingForSave)return;
        SyncRateStatus.Visibility=Visibility.Visible;
        SyncRateStatus.Text="正在检查采样率…";
        SyncRateStatus.Text=mixerPanel?.ChangingAudio==true
            ?"调音台正在应用设置，请稍后重试。"
            :await SynchronizeRates(selected.Value);
    }

    private async Task<string> SynchronizeRates(uint rate)
    {
        if(busy||closingForSave)return "正在操作设备，请稍后重试。";
        var initial=session.Snapshot;
        if(initial.Demo||!initial.Connected||initial.DeviceCount!=1)return "请连接一台 Livejack 后同步。";
        if(!initial.SampleRates.Contains(rate)||!AudioEndpointFormats.Rates.Contains(rate))
            return "请选择声卡和 Windows 均支持的采样率。";
        var mixer=mixerEnabled?mixerPanel:null;
        if(mixerEnabled&&mixer?.ReadyForSync!=true)return "请等待 Banana 连接并完成设置恢复。";
        var rates=mixer?.Rates;
        var changes=deviceChanges;
        var report="同步中断，请检查设备连接。";
        var usage=new List<string>();
        Endpoint[] targets=[];
        Endpoint[]? verified=null;
        bool driverConfirmed=false;
        void CheckDevice()
        {
            var current=session.Snapshot;
            if(changes!=deviceChanges||!current.Connected||current.DeviceCount!=1||current.DeviceId!=initial.DeviceId)
                throw new IOException("设备连接已变化，请重连后再同步。");
        }
        if(rates is not null)rates.Synchronizing=true;
        Pages.IsEnabled=false;
        meterSuspended=true;
        try
        {
            await FlushVolumes();
            CheckDevice();
            selection.Clear();
            await Run(async()=>
            {
                await StopMetersAndWaitAsync();
                await session.RefreshAsync();
                CheckDevice();
                targets=await Task.Run(AudioEndpointFormats.Read);
                RateVerification.RequirePair(targets);

                foreach(var endpoint in targets)
                {
                    try
                    {
                        var names=await Task.Run(()=>AudioEndpointFormats.ActivePrograms(endpoint.Id));
                        if(names.Length>0)usage.Add($"{RateVerification.Label(endpoint)}正在使用中（{string.Join("、",names)}）");
                    }
                    catch(Exception error) when(error is COMException or InvalidOperationException or ArgumentException)
                    {usage.Add("无法读取音频占用信息");}
                }
                CheckDevice();
                var hardwareChanged=session.Snapshot.SampleRate!=rate;
                var preferredChanged=mixer is not null&&mixer.Client.Get("Option.sr")!=rate;
                var issues=new List<string>();
                if(hardwareChanged)
                {
                    var setting=new Setting("rate",Value:checked((int)rate));
                    var reply=await session.ApplyAsync([setting]);
                    if(!reply.Success)issues.Add("声卡设置失败，"+reply.Message);
                    await session.RefreshAsync();
                    CheckDevice();
                    if(session.Snapshot.SampleRate!=rate)issues.Add("声卡未确认目标采样率");
                    if(issues.Count>0)
                    {
                        report=string.Join("。",issues.Concat(usage));
                        return;
                    }
                }
                driverConfirmed=true;
                RememberHardwareState([new("rate",Value:(int)rate)]);
                var changed=await RateVerification.ApplyWindowsAsync(targets,rate,CheckDevice,
                    ()=>Task.Run(AudioEndpointFormats.Read),AudioEndpointFormats.ApplyAsync,issues);
                CheckDevice();
                if(mixer is not null&&rates is not null)
                {
                    if(preferredChanged)await rates.ApplyBananaAsync(rate);
                    CheckDevice();
                    if(hardwareChanged||preferredChanged||changed)
                    {
                        await mixer.RestartEngineAsync();
                        CheckDevice();
                    }
                }
                await session.RefreshAsync();
                CheckDevice();
                var actual=await RateVerification.ReadPairAsync(targets,CheckDevice,()=>Task.Run(AudioEndpointFormats.Read));
                CheckDevice();
                verified=actual;
                issues.AddRange(RateVerification.Differences(targets,actual,rate));
                if(session.Snapshot.SampleRate!=rate)issues.Add("声卡实际采样率未匹配");
                if(mixer is not null&&(!mixer.Client.Refresh()||mixer.Client.Get("Option.sr")!=rate))
                    issues.Add("Banana 首选未确认");
                report=issues.Count==0
                    ?$"已同步到 {rate/1000d:0.###} kHz · 声卡、录音、播放"+(mixer is null?"":"、Banana 首选")
                    :"未完全同步。"+string.Join("。",issues.Concat(usage));
            },propagateErrors:true);
        }
        catch(Exception error) when(error is IOException or InvalidDataException or Win32Exception or COMException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or System.Text.Json.JsonException or ArgumentException)
        {
            report=string.Join("。",new[]{"未完成同步",error.Message.TrimEnd('。')}.Concat(usage));
        }
        finally
        {
            if(rates is not null)
            {
                try
                {
                    if(driverConfirmed)
                    {
                        var latest=verified??await Task.Run(AudioEndpointFormats.Read);
                        CheckDevice();
                        var confirmed=latest.Where(x=>targets.Any(t=>t.Id==x.Id&&t.Capture==x.Capture)).ToArray();
                        rates.RememberVerifiedFormats(confirmed,rate);
                        mixer!.FlushConfiguration();
                    }
                }
                catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or COMException or InvalidOperationException or Win32Exception or ArgumentException)
                {report+="。同步结果保存未确认，"+error.Message;}
                finally{rates.Synchronizing=false;}
            }
            meterSuspended=false;
            Pages.IsEnabled=true;
        }
        Record(report);
        return report;
    }
}
