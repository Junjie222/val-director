using System.Reflection;
using System.Text.Json;

// Exercise the real scene sampler without opening Studio, loading game data or using a GPU.
static class SceneKeyHoldChecks
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    internal static void Run(Func<string, Type> type, Action<string, bool, object?> check)
    {
        var animationType = type("SceneKeyAnimation");
        var tracksType = typeof(List<>).MakeGenericType(type("SceneKeyTrack"));
        object Key(long time, double[] value, string ease = "linear") => new { TimeMs = time, Value = value, Ease = ease };
        object Animation(string id, params object[] keys)
        {
            var tracks = JsonSerializer.Deserialize(JsonSerializer.Serialize(new[] { new { Property = id, Keys = keys } }), tracksType)!;
            return Activator.CreateInstance(animationType, tracks)!;
        }
        double[]? Property(object animation, string id, double time)
            => (double[]?)animationType.GetMethod("SampleProperty", All)!.Invoke(animation, [id, time]);
        bool Same(double[]? actual, params double[] expected)
            => actual is not null && actual.Length == expected.Length && actual.Zip(expected).All(p => Math.Abs(p.First - p.Second) < 1e-9);
        var settingsType = type("CompositionSettings");
        var baseline = Activator.CreateInstance(settingsType)!;
        settingsType.GetProperty("FocusDistanceCm", All)!.SetValue(baseline, 201.9);
        settingsType.GetProperty("DepthOfField", All)!.SetValue(baseline, true);
        settingsType.GetProperty("AutoFocus", All)!.SetValue(baseline, false);
        var sample = animationType.GetMethod("Sample", All, [settingsType, typeof(double)])!;
        object Sample(object animation, double time) => sample.Invoke(animation, [baseline, time])!;
        double Focus(object settings) => (double)settingsType.GetProperty("FocusDistanceCm", All)!.GetValue(settings)!;

        var focus = Animation("lens.focus", Key(1000, [201.9]), Key(3000, [530.2]));
        check("Focus remains at 5.302 m one frame after the final key instead of reverting to 2.019 m",
            Math.Abs(Focus(Sample(focus, 3000 + 1000d / 60)) - 530.2) < 1e-9, Focus(Sample(focus, 3000 + 1000d / 60)));
        foreach (var ease in new[] { "linear", "ease", "ease-in", "ease-out", "smooth", "hold" })
        {
            var animation = Animation("lens.focus", Key(1000, [201.9], ease), Key(3000, [530.2], ease));
            check($"{ease} keys hold exact first and last values outside their span, including fractional times",
                new[] { -1d, 0, 999, 999.999, 1000 }.All(t => Same(Property(animation, "lens.focus", t), 201.9)) &&
                new[] { 3000d, 3000.001, 3001, 3600000, double.MaxValue }.All(t => Same(Property(animation, "lens.focus", t), 530.2)), null);
            var single = Animation("lens.focus", Key(2000, [530.2], ease));
            check($"A single {ease} key holds its authored value before, at and after its time",
                new[] { -1d, 1999.999, 2000, 2000.001, 3600000 }.All(t => Same(Property(single, "lens.focus", t), 530.2)) &&
                Focus(Sample(single, 0)) == 530.2 && Focus(Sample(single, 3000)) == 530.2, null);
        }
        check("Linear focus interpolation and exact key values remain unchanged",
            Same(Property(focus, "lens.focus", 1000), 201.9) && Same(Property(focus, "lens.focus", 2000), 366.05) &&
            Same(Property(focus, "lens.focus", 3000), 530.2), null);
        var hold = Animation("look.exposure", Key(1000, [0], "hold"), Key(2000, [2], "hold"), Key(3000, [1], "hold"));
        check("Hold interpolation steps at each key and then holds the last key, not the preceding segment",
            Same(Property(hold, "look.exposure", 1999.9), 0) && Same(Property(hold, "look.exposure", 2000), 2) &&
            Same(Property(hold, "look.exposure", 2999.9), 2) && Same(Property(hold, "look.exposure", 3000), 1) &&
            Same(Property(hold, "look.exposure", 3000.1), 1), null);
        var angle = Animation("sun.azimuth", Key(1000, [170]), Key(3000, [-170]));
        var colour = Animation("fog.colour", Key(1000, [.1, .2, .3]), Key(3000, [.7, .8, .9]));
        check("Angle endpoints hold the exact authored wrapped angles without further extrapolation",
            Same(Property(angle, "sun.azimuth", 0), 170) && Same(Property(angle, "sun.azimuth", 3001), -170) &&
            Math.Abs(Math.Abs(Property(angle, "sun.azimuth", 2000)![0]) - 180) < 1e-9, null);
        check("Colour endpoints hold exact RGB values without running them through the colour blend",
            Same(Property(colour, "fog.colour", 0), .1, .2, .3) && Same(Property(colour, "fog.colour", 3001), .7, .8, .9), null);
        var returned = Property(colour, "fog.colour", 4000);
        if (returned is not null) returned[0] = 0;
        check("Mutating a held endpoint result cannot corrupt the animation snapshot",
            Same(Property(colour, "fog.colour", 4000), .7, .8, .9), null);
        var empty = animationType.GetField("Empty", All)!.GetValue(null)!;
        check("Unanimated properties still use the baseline unchanged",
            ReferenceEquals(Sample(empty, 5000), baseline) && Property(focus, "look.exposure", 5000) is null && Focus(baseline) == 201.9, null);
        check("Invalid sample times remain inactive instead of being clamped to a key",
            new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity }.All(t =>
                Property(focus, "lens.focus", t) is null && ReferenceEquals(Sample(focus, t), baseline)), null);

        var render = type("RenderSettings");
        var renderKeys = render.GetProperty("SceneKeys", All)!;
        var renderSettings = render.GetProperty("Composition", All)!;
        var oldKeys = renderKeys.GetValue(null);
        var oldSettings = renderSettings.GetValue(null);
        try
        {
            renderKeys.SetValue(null, focus);
            renderSettings.SetValue(null, baseline);
            check("The renderer-facing composition uses the held last focus value on later frames",
                Focus(render.GetMethod("CompositionAt", All)!.Invoke(null, [3001L])!) == 530.2 &&
                Focus(render.GetMethod("Animate", All)!.Invoke(null, [baseline, 3001L])!) == 530.2, null);
        }
        finally
        {
            renderKeys.SetValue(null, oldKeys);
            renderSettings.SetValue(null, oldSettings);
        }

        // Real sidebar binding/editor, but no window, renderer, replay or persistent user state.
        var editorType = type("SceneKeyEditor");
        var editor = Activator.CreateInstance(editorType)!;
        var source = JsonSerializer.Deserialize(JsonSerializer.Serialize(new[] { new { Property = "lens.focus",
            Keys = new[] { Key(1000, [201.9]), Key(3000, [530.2]) } } }), tracksType)!;
        editorType.GetMethod("Load", All)!.Invoke(editor, [source]);
        long playhead = 4000;
        var binding = Activator.CreateInstance(type("SceneKeyBinding"), editor, new Func<long>(() => playhead), new Action<long>(t => playhead = t))!;
        Delegate Typed(string method, Type argument, params object[] args)
            => (Delegate)typeof(SceneKeyHoldChecks).GetMethod(method, All)!.MakeGenericMethod(argument).Invoke(null, args)!;
        var rowsType = type("SceneKeyRows");
        var rows = Activator.CreateInstance(rowsType, Typed(nameof(Getter), settingsType, new Func<object>(() => baseline)),
            Typed(nameof(Setter), settingsType, new Action<object>(s => baseline = s)))!;
        rowsType.GetMethod("Bind", All)!.Invoke(rows, [binding]);
        string? tint = null;
        var toggle = rowsType.GetMethod("Add", All)!.Invoke(rows, ["lens.focus", new System.Windows.Controls.Border(),
            Typed(nameof(Setter), type("KeyMark"), new Action<object>(v => tint = v.ToString()))])!;
        void Refresh() => rowsType.GetMethod("Refresh", All)!.Invoke(rows, null);
        object Shown() => rowsType.GetMethod("Shown", All)!.Invoke(rows, null)!;
        string? Mark() => toggle.GetType().GetProperty("Mark", All)!.GetValue(toggle)!.ToString();
        Refresh();
        check("The sidebar shows the held value as animated after the last key",
            Focus(Shown()) == 530.2 && Mark() == "Outside" && tint == "Between", new { Value = Focus(Shown()), Mark = Mark(), Tint = tint });
        var edited = Typed(nameof(Edit), settingsType, new Func<object, object>(settings =>
        {
            var next = settingsType.GetMethod("<Clone>$", All)!.Invoke(settings, null)!;
            settingsType.GetProperty("FocusDistanceCm", All)!.SetValue(next, 640d);
            return next;
        }));
        rowsType.GetMethod("Apply", All)!.Invoke(rows, [edited, null]);
        Refresh();
        check("Editing a held value adds a new key at the playhead without changing the baseline",
            Focus(Shown()) == 640 && Focus(baseline) == 201.9 && Mark() == "OnKey" &&
            editorType.GetMethod("KeyAt", All)!.Invoke(editor, ["lens.focus", 4000L]) is not null, null);
        editorType.GetMethod("Undo", All)!.Invoke(editor, null);
        check("Undoing a new endpoint restores the previous last-key hold", Focus(Shown()) == 530.2, Focus(Shown()));
        editorType.GetMethod("Redo", All)!.Invoke(editor, null);
        check("Redoing a new endpoint restores its held value", Focus(Shown()) == 640, Focus(Shown()));
        editorType.GetMethod("DeleteKey", All)!.Invoke(editor, ["lens.focus", 4000L]);
        editorType.GetMethod("DeleteKey", All)!.Invoke(editor, ["lens.focus", 1000L]);
        playhead = 3000;
        Refresh();
        check("One remaining key is a normal authored key, not an incomplete animation",
            Focus(Shown()) == 530.2 && Mark() == "OnKey" && tint == "OnKey", new { Value = Focus(Shown()), Mark = Mark(), Tint = tint });
        playhead = 0;
        Refresh();
        check("The sidebar holds one remaining key before its timestamp", Focus(Shown()) == 530.2 && tint == "Between", Focus(Shown()));
        var exported = editorType.GetMethod("Export", All)!.Invoke(editor, null)!;
        var reopened = Activator.CreateInstance(editorType)!;
        editorType.GetMethod("Load", All)!.Invoke(reopened, [JsonSerializer.Deserialize(JsonSerializer.Serialize(exported, tracksType), tracksType)]);
        var reopenedAnimation = editorType.GetProperty("Animation", All)!.GetValue(reopened)!;
        check("Saved and reopened tracks preserve their single-key hold", Focus(Sample(reopenedAnimation, 9000)) == 530.2, null);
        editorType.GetMethod("DeleteKey", All)!.Invoke(editor, ["lens.focus", 3000L]);
        Refresh();
        check("Deleting the final remaining key restores the unanimated value and state",
            Focus(Shown()) == 201.9 && Mark() == "None" && tint == "None", null);
    }

    static Delegate Getter<T>(Func<object> get) => new Func<T>(() => (T)get());
    static Delegate Setter<T>(Action<object> set) => new Action<T>(value => set(value!));
    static Delegate Edit<T>(Func<object, object> edit) => new Func<T, T>(value => (T)edit(value!));
}
