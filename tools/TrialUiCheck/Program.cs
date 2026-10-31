using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using BveShadow;
using BveShadow.Core;

internal static class Program
{
    private static int checks;
    [STAThread] private static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception e) { File.WriteAllText(Path.Combine(args[0],"failure.txt"), e.GetType().FullName+Environment.NewLine+e.Message+Environment.NewLine+e.StackTrace); return 1; }
    }
    private static int Run(string[] args)
    {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        string output = Path.GetFullPath(args[0]); Directory.CreateDirectory(output);
        var initial = new[]{"IniVersion=2", "Strength=0.9", "Weather=route"};
        string[] current = initial;
        var received = new List<KeyValuePair<string,string>>();
        bool on = true;
        using (var form = new TrialSettingsForm(()=>current,()=>on,(key,value)=>{
            received.Add(new KeyValuePair<string,string>(key,value));
            if(key=="Enabled") on=value=="true";
            else current=ShadowSettings.Overlay(current,new[]{new KeyValuePair<string,string>(key,value)}).ToArray();
        },()=>{ current=initial;on=true; })) {
            form.Show(); Application.DoEvents();
            var tabs = (TabControl)typeof(TrialSettingsForm).GetField("tabs",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);
            var grid = (PropertyGrid)typeof(TrialSettingsForm).GetField("grid",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);
            var toggle=(CheckBox)typeof(TrialSettingsForm).GetField("enabled",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);
            File.WriteAllText(Path.Combine(output,"ui-state.txt"),"tabs="+tabs.TabPages.Count+" selected="+tabs.SelectedIndex+" grid="+(grid.SelectedObject==null?"null":grid.SelectedObject.GetType().FullName));
            Check(received.Count==0,"opening does not change settings");
            toggle.Checked=false; Application.DoEvents();
            Check(!on,"enable control dispatches change");
            toggle.Checked=true;
            for(int i=0;i<tabs.TabPages.Count;i++) {
                tabs.SelectedIndex=i; Application.DoEvents();
                var descriptor=(ICustomTypeDescriptor)grid.SelectedObject;
                foreach(PropertyDescriptor property in descriptor.GetProperties()) {
                    object owner=descriptor.GetPropertyOwner(property);
                    object value=property.GetValue(owner);
                    Check(value!=null,"property visible: "+property.Name);
                    property.SetValue(owner,value);
                }
                grid.Refresh(); Application.DoEvents();
                Check(grid.Width>450 && grid.Height>300,"property grid has usable bounds");
                foreach(Button b in Find<Button>(form)) Check(b.Right<=b.Parent.ClientSize.Width+2,"button fits: "+b.Text);
                Capture(form,Path.Combine(output,"tab-"+(i+1)+".png"));
            }
            Find<Button>(form).Single(x=>x.Text=="起動時の値に戻す").PerformClick();
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while(clock.ElapsedMilliseconds<350) {Application.DoEvents();System.Threading.Thread.Sleep(10);}
            Check(current.SequenceEqual(initial),"reset restores startup lines without a file write");
            Check(on,"reset restores enabled state");
            Find<Button>(form).Single(x=>x.Text=="現在値を取得").PerformClick();
            Application.DoEvents();
            var refreshed=(TrialSettingsModel)typeof(TrialSettingsForm).GetField("model",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);
            Check(refreshed.Settings.Strength==0.9f,"refresh reads restored startup values");
            tabs.SelectedIndex=0; form.ClientSize=new Size(550,480); Application.DoEvents();
            Capture(form,Path.Combine(output,"minimum-size.png"));
            form.ClientSize=new Size(620,650); form.Scale(new SizeF(1.5f,1.5f)); Application.DoEvents();
            Capture(form,Path.Combine(output,"scale-150.png"));
            Check(grid.Width>600,"scaled grid grows");
            form.Close();
        }
        using(var form=new TrialSettingsForm(()=>current,()=>on,(k,v)=>{},()=>{})) {
            form.Show(); Application.DoEvents(); Check(form.Visible,"window can be reopened"); form.Close();
        }
        using(var host=new TrialSettingsHost(()=>current,()=>on,(k,v)=>{},()=>{})) {
            host.Open(); Application.DoEvents();
            host.Open(); Application.DoEvents();
            Check(Application.OpenForms.Cast<Form>().Count(x=>x is TrialSettingsForm)==1,"repeated open reuses one window");
            host.Dispose(); Application.DoEvents();
            Check(Application.OpenForms.Cast<Form>().All(x=>!(x is TrialSettingsForm)),"host disposal closes the window");
            host.Open(); Check(Application.OpenForms.Count==0,"disposed host cannot reopen");
        }
        File.WriteAllText(Path.Combine(output,"result.txt"),"PASS "+checks+" UI harness checks. BVE was not started.");
        Console.WriteLine("PASS "+checks+" UI harness checks"); return 0;
    }
    private static IEnumerable<T> Find<T>(Control parent) where T:Control
    {
        foreach(Control c in parent.Controls) { if(c is T) yield return (T)c; foreach(T child in Find<T>(c)) yield return child; }
    }
    private static void Capture(Form form,string path) { using(var b=new Bitmap(form.Width,form.Height)) {form.DrawToBitmap(b,new Rectangle(Point.Empty,b.Size));b.Save(path);} }
    private static void Check(bool condition,string label) {if(!condition)throw new Exception("FAIL "+label);checks++;}
}
namespace BveShadow { internal static class Log { public static void Write(string message,Exception e) {throw new Exception(message,e);} } }
