using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using RevitMCP.Tests;

internal static class Program
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
    private static Type _jobs;
    private static Type _jobType;
    private static IDictionary _registry;
    private static int _checks;

    [STAThread]
    private static int Main()
    {
        if (!RevitAssemblies.TryInstallResolver()) return 2;
        try { Run(); Console.WriteLine($"Passed {_checks} interaction and WPF checks."); return 0; }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        Assembly assembly = typeof(RevitMCP.Core.CommandExecutor).Assembly;
        _jobs = assembly.GetType("RevitMCP.Core.LinkDisplayCopyJobs", true);
        _jobType = _jobs.GetNestedType("Job", BindingFlags.NonPublic);
        _registry = (IDictionary)_jobs.GetField("Jobs", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        CheckDocumentEqualityCalls(assembly);
        CheckViewTypeLabels(assembly);

        object token = new object();
        object job = CreateJob(token);
        string id = (string)Field(job, "Id");
        var selection = new JObject { ["sourceId"] = 1, ["targetIds"] = new JArray(2), ["mode"] = "all", ["linkTypeIds"] = new JArray() };
        Call("Submit", id, selection);
        selection["sourceId"] = 999;
        Check("submitted data is cloned", Get(id)["selection"].Value<int>("sourceId") == 1);
        JObject snapshot = Get(id);
        snapshot["selection"]["sourceId"] = 555;
        Check("returned snapshot cannot mutate job", Get(id)["selection"].Value<int>("sourceId") == 1);
        bool duplicateRejected = false;
        try { Call("Submit", id, selection); }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { duplicateRejected = true; }
        Check("duplicate submit rejected", duplicateRejected);
        Call("CancelPending", "disconnect", new object());
        Check("old connection cannot cancel new work", Get(id).Value<string>("status") == "ready");
        Call("CancelPending", "disconnect", token);
        Check("own connection cancels pending work", Get(id).Value<string>("status") == "cancelled");

        foreach (string state in new[] { "awaiting_input", "ready", "queued" })
        {
            job = CreateJob(token);
            Set(job, "Status", state);
            id = (string)Field(job, "Id");
            Call("Cancel", id, "cancel");
            Check(state + " is cancellable", Get(id).Value<string>("status") == "cancelled");
        }
        foreach (string state in new[] { "running", "completed", "failed", "cancelled" })
        {
            job = CreateJob(token);
            Set(job, "Status", state);
            id = (string)Field(job, "Id");
            Call("Cancel", id, "cancel");
            Check(state + " is preserved", Get(id).Value<string>("status") == state);
        }
        job = CreateJob(token);
        id = (string)Field(job, "Id");
        int submitted = 0;
        Parallel.For(0, 20, index =>
        {
            try { Call("Submit", id, selection); System.Threading.Interlocked.Increment(ref submitted); }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { }
        });
        Check("concurrent confirmation submits once", submitted == 1);

        _registry.Clear();
        job = CreateJob(token);
        id = (string)Field(job, "Id");
        int reveals = 0;
        Set(job, "Reveal", new Action(() =>
        {
            reveals++;
            Check("reveal runs outside state lock", Task.Run(() => Get(id)).Wait(TimeSpan.FromSeconds(2)));
        }));
        Check("waiting message directs user to Revit", Get(id).Value<string>("message") == "視窗已在 Revit 開啟，請完成選擇。");
        for (int index = 0; index < 5; index++) Get(id);
        Check("polling does not activate window", reveals == 0);
        JObject reopened = (JObject)Call("RevealActive", token);
        Check("reopen retains request ID", reopened.Value<string>("requestId") == id);
        Call("RevealActive", token);
        Check("each explicit reopen invokes callback", reveals == 2);
        bool wrongOwnerRejected = false;
        try { Call("RevealActive", new object()); }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { wrongOwnerRejected = true; }
        Check("other connection cannot reveal interaction", wrongOwnerRejected && reveals == 2);
        Set(job, "Status", "completed");
        Check("completed interaction is not revealed", Call("RevealActive", token) == null && reveals == 2);

        // Construct the real WPF pages with DTO data. No model or transaction API is called.
        Type choiceType = assembly.GetType("RevitMCP.Core.LinkDisplayChoice", true);
        IList views = (IList)Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(choiceType));
        views.Add(Choice(choiceType, 1, "來源平面", "視圖", "平面"));
        views.Add(Choice(choiceType, 2, "目標樣板", "視圖樣板", "3D"));
        views.Add(Choice(choiceType, 3, "來源天花", "視圖", "天花平面"));
        _registry.Clear();
        job = CreateJob(token);
        Type windowType = assembly.GetType("RevitMCP.UI.LinkDisplayCopyWindow", true);
        var window = (Window)Activator.CreateInstance(windowType, Hidden, null, new object[] { job, views }, null);
        try
        {
            Check("window title translated", window.Title == "複製連結顯示設定");
            Check("source starts unselected", ((DataGrid)Private(window, "_table")).SelectedItem == null);
            Check("source page has next", Buttons(window).Contains("下一步"));
            var typeFilter = (ComboBox)Private(window, "_type");
            Check("view filter separates floor, ceiling and 3D", typeFilter.Items.Contains("平面") &&
                typeFilter.Items.Contains("天花平面") && typeFilter.Items.Contains("3D"));
            typeFilter.SelectedItem = "天花平面";
            Check("ceiling filter only shows ceiling plans", ((DataGrid)Private(window, "_table")).Items.Count == 1 &&
                ((DataGrid)Private(window, "_table")).Items[0] == views[2]);
            typeFilter.SelectedIndex = 0;
            IList targets = (IList)Private(window, "_targets");
            targets.Add(views[1]);
            choiceType.GetProperty("Selected").SetValue(views[1], true);
            Page(window, 1);
            Check("target has both modes", Buttons(window).Contains("複製全部連結") && Buttons(window).Contains("選擇複製連結模型"));
            Render(window, "targets");
            IList links = (IList)Private(window, "_links");
            object supported = Choice(choiceType, 10, "支援的連結", "連結類型", null);
            object unsupported = Choice(choiceType, 11, "自訂連結", "連結類型", null);
            choiceType.GetProperty("CanSelect").SetValue(unsupported, false);
            choiceType.GetProperty("Support").SetValue(unsupported, "2024 不支援單獨複製");
            links.Add(supported);
            links.Add(unsupported);
            Page(window, 2);
            Check("link page returns to targets", Buttons(window).Contains("返回目標"));
            windowType.GetMethod("SetVisible", Hidden).Invoke(window, new object[] { true });
            Check("select visible includes supported links", (bool)choiceType.GetProperty("Selected").GetValue(supported));
            Check("select visible skips unsupported links", !(bool)choiceType.GetProperty("Selected").GetValue(unsupported));
            Render(window, "links");
            Page(window, 1);
            Check("return preserves target selection", (bool)choiceType.GetProperty("Selected").GetValue(views[1]));
            ((TextBox)Private(window, "_search")).Text = "不存在";
            Check("search filters rows", ((DataGrid)Private(window, "_table")).Items.Count == 0);
            Check("hidden checked targets remain selected", ((Button)Private(window, "_primary")).IsEnabled);
            Page(window, 0);
            Check("source page returns independently", ((DataGrid)Private(window, "_table")).Items.Count == views.Count);
            Render(window, "source");
            CheckWindowActivation(window, job);
        }
        finally
        {
            window.Close();
            Check("closing releases reveal callback", Field(job, "Reveal") == null);
        }
    }

    private static void CheckViewTypeLabels(Assembly assembly)
    {
        var method = assembly.GetType("RevitMCP.Core.LinkDisplayCopyService", true)
            .GetMethod("Group", BindingFlags.Static | BindingFlags.NonPublic);
        Type viewType = method.GetParameters()[0].ParameterType;
        var labels = new Dictionary<string, string>
        {
            ["FloorPlan"] = "平面", ["CeilingPlan"] = "天花平面", ["EngineeringPlan"] = "結構平面",
            ["AreaPlan"] = "面積平面", ["ThreeD"] = "3D"
        };
        foreach (var label in labels)
            Check(label.Key + " view label", (string)method.Invoke(null, new[] { Enum.Parse(viewType, label.Key) }) == label.Value);
    }

    // Inspect the compiled callers: this regression can silently pass every offline UI test.
    // Native Document wrappers can only be constructed by Revit, so do not substitute fake ones.
    private static void CheckDocumentEqualityCalls(Assembly assembly)
    {
        string revitDirectory = RevitAssemblies.ResolveRevitDir(out string error);
        ResolveEventHandler resolver = (sender, args) =>
        {
            string name = new AssemblyName(args.Name).Name;
            var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);
            if (loaded != null) return Assembly.ReflectionOnlyLoadFrom(loaded.Location);
            string path = Path.Combine(revitDirectory, name + ".dll");
            return File.Exists(path) ? Assembly.ReflectionOnlyLoadFrom(path) : Assembly.ReflectionOnlyLoad(args.Name);
        };
        AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve += resolver;
        try
        {
            // Read metadata without loading the native UI runtime outside the Revit host.
            var metadata = Assembly.ReflectionOnlyLoadFrom(assembly.Location);
            var service = metadata.GetType("RevitMCP.Core.LinkDisplayCopyService", true);
            var documentType = service.GetField("LinksParameter", BindingFlags.NonPublic | BindingFlags.Static)
                .FieldType.Assembly.GetType("Autodesk.Revit.DB.Document", true);
            Check("Revit Document overrides virtual equality", documentType.GetMethod("Equals").DeclaringType == documentType);
            var requireDocument = service.GetMethod("RequireDocument", BindingFlags.Static | BindingFlags.NonPublic);
            Check("active document guard uses native value equality", CallsDocumentEquals(requireDocument));
            var closingPredicate = metadata.GetType(_jobs.FullName).GetNestedTypes(BindingFlags.NonPublic)
                .SelectMany(type => type.GetMethods(Hidden))
                .Single(method => method.Name.StartsWith("<DocumentClosing>", StringComparison.Ordinal));
            Check("document closing uses native value equality", CallsDocumentEquals(closingPredicate));
        }
        finally { AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve -= resolver; }
    }

    private static bool CallsDocumentEquals(MethodInfo method)
    {
        var opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(OpCode))
            .Select(field => (OpCode)field.GetValue(null)).ToDictionary(op => op.Value);
        byte[] il = method.GetMethodBody().GetILAsByteArray();
        var calls = new List<MethodBase>();
        for (int offset = 0; offset < il.Length;)
        {
            short value = il[offset++];
            if (value == 0xfe) value = unchecked((short)(0xfe00 | il[offset++]));
            OpCode opcode = opcodes[value];
            if (opcode == OpCodes.Call || opcode == OpCodes.Callvirt)
                calls.Add(method.Module.ResolveMethod(BitConverter.ToInt32(il, offset)));
            switch (opcode.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar: offset += 1; break;
                case OperandType.InlineVar: offset += 2; break;
                case OperandType.InlineI8:
                case OperandType.InlineR: offset += 8; break;
                case OperandType.InlineSwitch:
                    offset += 4 + 4 * BitConverter.ToInt32(il, offset); break;
                default: offset += 4; break;
            }
        }
        return calls.Any(call => !call.IsStatic && call.Name == "Equals" &&
                (call.DeclaringType.FullName == "Autodesk.Revit.DB.Document" || call.DeclaringType.FullName == "System.Object")) &&
            !calls.Any(call => call.DeclaringType.FullName == "System.Object" && call.Name == "ReferenceEquals");
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void CheckWindowActivation(Window window, object job)
    {
        var owner = new Window { Title = "視窗喚回測試擁有者", Width = 320, Height = 200, ShowInTaskbar = false };
        var other = new Window { Title = "視窗喚回測試前景", Width = 320, Height = 200, ShowInTaskbar = false };
        try
        {
            owner.Show();
            new WindowInteropHelper(window).Owner = new WindowInteropHelper(owner).Handle;
            owner.WindowState = WindowState.Minimized;
            window.GetType().GetMethod("ShowAndActivate", Hidden).Invoke(window, null);
            PumpDispatcher();
            Check("initial open restores minimized owner", owner.WindowState != WindowState.Minimized);
            Check("initial open shows tool", window.IsVisible && window.IsLoaded);
            Check("initial activation restores topmost", !window.Topmost);

            Page(window, 1);
            window.WindowState = WindowState.Minimized;
            Call("RevealActive", Field(job, "ConnectionToken"));
            PumpDispatcher();
            Check("reopen restores minimized tool", window.WindowState == WindowState.Normal);
            Check("reopen preserves current page", (int)Private(window, "_page") == 1);
            Check("reopen preserves target checkboxes", ((IList)Private(window, "_targets")).Cast<object>()
                .Any(row => (bool)row.GetType().GetProperty("Selected").GetValue(row)));

            other.Show();
            other.Activate();
            PumpDispatcher();
            Call("RevealActive", Field(job, "ConnectionToken"));
            PumpDispatcher();
            Check("reopen foregrounds tool", GetForegroundWindow() == new WindowInteropHelper(window).Handle);
            Check("reopen leaves tool non-topmost", !window.Topmost);
            other.Activate();
            PumpDispatcher();
            Check("user can switch to another window", GetForegroundWindow() == new WindowInteropHelper(other).Handle);
            Get((string)Field(job, "Id"));
            PumpDispatcher();
            Check("status preserves foreground window", GetForegroundWindow() == new WindowInteropHelper(other).Handle);
        }
        finally
        {
            window.Close();
            other.Close();
            owner.Close();
        }
    }

    private static void Render(Window window, string page)
    {
        var root = (Grid)window.Content;
        root.Measure(new Size(940, 660));
        root.Arrange(new Rect(0, 0, 940, 660));
        root.UpdateLayout();
        Check(page + " action fits layout", ((Button)Private(window, "_primary")).ActualHeight > 20);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(940, 660, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using (var stream = System.IO.File.Create(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, page + ".png")))
            encoder.Save(stream);
    }

    private static object Choice(Type type, long id, string name, string kind, string group)
    {
        object row = Activator.CreateInstance(type, true);
        type.GetProperty("Id").SetValue(row, id);
        type.GetProperty("Name").SetValue(row, name);
        type.GetProperty("Kind").SetValue(row, kind);
        type.GetProperty("Group").SetValue(row, group);
        return row;
    }
    private static string[] Buttons(Window window) => ((Grid)window.Content).Children.OfType<StackPanel>()
        .SelectMany(p => p.Children.OfType<WrapPanel>()).SelectMany(p => p.Children.OfType<Button>())
        .Select(b => b.Content.ToString()).ToArray();
    private static void Page(object window, int page) => window.GetType().GetMethod("ShowPage", Hidden).Invoke(window, new object[] { page });
    private static object Private(object target, string name) => target.GetType().GetField(name, Hidden).GetValue(target);
    private static object Field(object job, string name) => _jobType.GetField(name, Hidden).GetValue(job);
    private static void Set(object job, string name, object value) => _jobType.GetField(name, Hidden).SetValue(job, value);
    private static object CreateJob(object token)
    {
        object job = Activator.CreateInstance(_jobType, true);
        Set(job, "ConnectionToken", token);
        Set(job, "DocumentName", "Test document");
        _registry.Add(Field(job, "Id"), job);
        return job;
    }
    private static object Call(string name, params object[] args) => _jobs.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, args);
    private static JObject Get(string id) => (JObject)Call("Get", id);
    private static void Check(string label, bool passed)
    {
        _checks++;
        Console.WriteLine((passed ? "PASS " : "FAIL ") + label);
        if (!passed) throw new Exception(label);
    }
}
