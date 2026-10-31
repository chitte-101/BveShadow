using System;
using System.Reflection;
using BveShadow.Core;
using BveShadow.Rendering;
using SlimDX.Direct3D9;

internal static class ResourceChecks
{
    public static void Run(Device device,string output,Action<string,bool,string> record)
    {
        var settings=ShadowSettings.Parse(new[]{"Resolution=512","Cascades=20"},null);
        var ensure=typeof(ShadowRenderer).GetMethod("EnsureResources",BindingFlags.Instance|BindingFlags.NonPublic);
        var resolution=typeof(ShadowRenderer).GetField("Resolution",BindingFlags.Instance|BindingFlags.NonPublic);
        var atlas=typeof(ShadowRenderer).GetField("ShadowAtlas",BindingFlags.Instance|BindingFlags.NonPublic);
        using(var renderer=new ShadowRenderer(settings,new DiagnosticsCapture(output,false))) {
            ensure.Invoke(renderer,new object[]{device});
            object first=atlas.GetValue(renderer);
            record("initial-atlas",(int)resolution.GetValue(renderer)==512,"Initial 512 px atlas is created on the real D3D9 device.");
            settings.CopyFrom(ShadowSettings.Parse(new[]{"Resolution=1024","Cascades=20"},null));
            ensure.Invoke(renderer,new object[]{device});
            object second=atlas.GetValue(renderer);
            record("resolution-reallocated",(int)resolution.GetValue(renderer)==1024&&!ReferenceEquals(first,second),"A resolution-only change creates a 1024 px atlas.");
            ensure.Invoke(renderer,new object[]{device});
            record("stable-atlas-reused",ReferenceEquals(second,atlas.GetValue(renderer)),"An unchanged setting reuses the existing atlas.");
            settings.CopyFrom(ShadowSettings.Parse(new[]{"Resolution=512","Cascades=20,60,200"},null));
            ensure.Invoke(renderer,new object[]{device});
            record("quality-and-resolution-change",(int)resolution.GetValue(renderer)==512&&!ReferenceEquals(second,atlas.GetValue(renderer)),"Changing cascade count and resolution recreates resources.");
        }
    }
}
