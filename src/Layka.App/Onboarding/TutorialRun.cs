using Layka.Editing;
using Layka.IO;
using Layka.Vision;
using Layka.Model;
using Layka.Rendering;
using Layka.Selections;
using SkiaSharp;
using static Layka.App.Onboarding.TutorialCatalog;

namespace Layka.App.Onboarding;

internal sealed class TutorialRun(TutorialStart start, bool offerSetup, EditorSession? previous, string? checkpointFolder = null)
{
    internal Tutorial Topic => start.Lesson;
    internal string Id => Topic.Id;
    internal EditorSession Editor { get; private set; } = null!;
    internal EditorSession? Previous => previous;
    internal bool Course => start.Course;
    internal bool OfferSetup = offerSetup;
    internal int Step;
    internal int Reached;
    internal bool Complete => Step == Topic.Steps.Length;
    internal bool Aligned = start.Lesson.Id is not ("02б" or "02в");
    internal bool IsEdit => Id is "02а" or "02б" or "02в" or "08" or "09" or "10";
    internal string Operation => Id == "08" && Step >= 2 ? "expand" : Id;
    internal bool SawTexture, Compared, Switched, Hidden;
    internal MoGeMap? Surface;
    internal SceneDepthEffect? Analysis;
    internal Document? Resource;
    internal string ResourceName = "Poster";
    internal Layer? Shadow => Editor.Document.AllLayers().FirstOrDefault(l => l.Tags.Contains("scene-shadow"));
    internal Layer? Heading => LayoutGroup?.Children.FirstOrDefault(l => l.Text?.Text.Contains("MARKET") == true) ?? Find("FRUIT MARKET");
    private string ResourceFile => Checkpoint + ".resource";
    internal double Zoom;
    internal long History;
    internal int Painted;
    internal SmartMockupDraft.State? Print;
    internal SceneDepthControls? Depth;
    internal Guid? Reference;
    internal string? Feedback;
    internal Dictionary<string, DockPanelState>? Layout;
    internal bool ToolsOpen;
    private string Checkpoint => Path.Combine(checkpointFolder ?? Path.Combine(AppPaths.Config, "tutorial"), Id + "-v2.lk");
    private bool SaveProgress => Settings.Persist || checkpointFolder != null;
    private SKBitmap? lastSelection;
    private SKRectI lastBounds;

    internal void Open(Settings settings)
    {
        var files = Required(Id);
        var progress = start.Resume ? Topic.Progress(settings) : 0;
        Document? scene = Id is "03" or "11" or "04" ? ProjectFile.Load(PathOf(files[0])) : null;
        if (scene != null)
        {
            if (Id == "04")
            {
                Surface = scene.Layers.Last().SmartMockup?.PhotoDepth ?? throw new InvalidDataException("Missing surface");
                scene.Layers.RemoveAt(scene.Layers.Count - 1);
                var print = Layer.Raster("Козочка", ImageFiles.Load(PathOf(files[1])));
                double width = scene.Width * .89, height = width * print.Pixels!.Height / print.Pixels.Width;
                print.Transform = print.Transform with { Width = width, Height = height,
                    X = (scene.Width - width) / 2, Y = (scene.Height - height) / 2 };
                scene.Layers.Add(print);
            }
            else
            {
                Analysis = scene.Layers.First(l => l.SceneDepth != null).SceneDepth;
                scene.Layers.RemoveAll(l => l.SceneDepth != null);
            }
            scene.SetActive(scene.Layers.Last().Id);
        }
        if (Id == "05" && progress >= 5 && progress < Topic.Steps.Length && SaveProgress)
        {
            if (File.Exists(ResourceFile)) Resource = LoadPosterCheckpoint(ResourceFile);
            else progress = 0;
        }
        if (progress > 0 && progress < Topic.Steps.Length && SaveProgress && File.Exists(Checkpoint))
        {
            Editor = Id == "07" ? NewLamb() : LessonSession.Create(Id == "05" ? LoadPosterCheckpoint(Checkpoint) : ProjectFile.Load(Checkpoint));
            Step = Reached = progress;
        }
        else if (Id == "07") Editor = NewLamb();
        else if (IsEdit && Id != "10")
        {
            var source = ImageFiles.Load(PathOf(files[0]));
            if (Id == "08")
            {
                using var full = source;
                var height = LessonEdits.Expansion.Height;
                source = EditorSession.Resample(full, (int)Math.Round((double)full.Width * height / full.Height), height);
            }
            var doc = new Document(source.Width, source.Height);
            var layer = Layer.Raster(Id switch
            {
                "02а" => "Вазы", "08" => "Микроавтобус", "09" => "Кресло", _ => "Натюрморт"
            }, source);
            doc.Layers.Add(layer);
            doc.SetActive(layer.Id);
            Editor = LessonSession.Create(doc);
        }
        else
        {
            var doc = scene ?? ProjectFile.Load(PathOf(files[0]));
            if (Id == "06")
            {
                var photo = doc.Layers.Single(l => l.Name == "Луг");
                doc.Layers.Clear();
                doc.Layers.Add(photo);
                var grey = Pixels.Clone(photo.Pixels!);
                using (var canvas = new SKCanvas(grey))
                using (var filter = SKColorFilter.CreateColorMatrix(new float[] {
                    .213f,.715f,.072f,0,0, .213f,.715f,.072f,0,0, .213f,.715f,.072f,0,0, 0,0,0,1,0 }))
                using (var paint = new SKPaint { ColorFilter = filter })
                    canvas.DrawBitmap(photo.Pixels!, 0, 0, paint);
                var top = Layer.Raster("Чёрно-белое фото", grey);
                top.Mask = Pixels.NewMask(grey.Width, grey.Height, 255);
                doc.Layers.Add(top);
                doc.SetActive(top.Id);
            }
            if (Id is "05" or "10") doc.SetActive(null);
            Editor = LessonSession.Create(doc);
        }
        if (Id == "07" && Step == 0) Editor.Document.SetActive(null);
        if (Id == "10" && Step >= 1 && Editor.Document.Layers.Count == 2)
            Editor.SelectLayer(Find("Кружка")!.Id);
        Editor.SuggestedName = T("Урок ", "Lesson ") + Topic.Number.ToString("00");
        if (Step == 0) Editor.Tool = Tool.Move;
        if (Step > 0 && Editor.Selection == null && Editor.Document.Layers.Count == 1)
        {
            if (Id == "02а") UseSelection(LessonEdits.Vase);
            if (Id == "08" && Step == 1) UseSelection(LessonEdits.Hiker);
        }
        if (Id == "06")
        {
            if (Step > 0) Editor.Tool = Tool.Brush;
            Editor.PaintBrush = new() { Size = 44, Hardness = .74 };
            Editor.EditingMask = true;
            Editor.Foreground = Step >= 3 ? SKColors.White : SKColors.Black;
            Editor.Background = Step >= 3 ? SKColors.Black : SKColors.White;
            Editor.EditingMask = Step > 0;
        }
        if (Id == "02б" && Step >= 2 || Id == "02в" && Step > 3) Aligned = true;
        if (Id == "03" && Step <= 2 && Effect(SceneDepthKind.FocusBlur) == null || Id == "11" && Effect(SceneDepthKind.SceneLight) == null ||
            Id == "04" && Editor.ActiveLayer?.SmartMockup == null) Step = Reached = 0;
        if (Id == "03" && Step >= 3 && Effect(SceneDepthKind.Fog) == null) Step = Reached = 2;
        EditorSession NewLamb() => LessonSession.BackgroundRemoval(ImageFiles.Load(PathOf(files[0])),
            ImageFiles.Load(PathOf(files[1])), "Барашек");
    }

    internal void Save(Settings settings)
    {
        if (Topic.Progress(settings) == Topic.Steps.Length) Step = Topic.Steps.Length;
        else Step = Math.Max(Reached, Step);
        if (SaveProgress)
        {
            try
            {
                if (!Complete && Step > 0)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Checkpoint)!);
                    if (Resource != null) ProjectFile.Save(Resource, ResourceFile);
                    ProjectFile.Save(Editor.Document, Checkpoint);
                }
                else
                {
                    if (File.Exists(Checkpoint)) File.Delete(Checkpoint);
                    if (File.Exists(ResourceFile)) File.Delete(ResourceFile);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                if (!Complete) Step = 0;
            }
        }
        settings.TutorialProgress[Id] = Step;
        settings.SaveInBackground();
    }

    // Only the private lesson checkpoint can carry the previous poster copy.
    private static Document LoadPosterCheckpoint(string path)
    {
        var doc = ProjectFile.Load(path);
        Document? template = null;
        EditorSession? editor = null;
        foreach (var layer in doc.AllLayers().ToArray())
        {
            layer.Name = layer.Name switch
            {
                "Фруктовый рынок" => "FRUIT MARKET", "Городской сад" => "CITY GARDEN", "16 августа" => "16 AUGUST",
                "Персик" => "Peach", "Яблоко" => "Apple", "Фон" => "Background", _ => layer.Name
            };
            if (layer.Text is not { } style) continue;
            if (style.Text is "Сезон" or "летний" or "хруст")
            {
                template ??= ProjectFile.Load(PathOf(style.Text == "Сезон" ? "05-type.lk" : "01-start.lk"));
                var original = template.Layers.FirstOrDefault(l => l.Id == layer.Id);
                if (original?.Text == null) continue;
                layer.Text = original.Text;
                layer.Pixels = original.Pixels;
                layer.Transform = original.Transform;
                layer.Name = original.Name;
                continue;
            }
            var label = style.Text switch
            {
                "ФРУКТОВЫЙ РЫНОК" => "FRUIT MARKET", "ФРУКТОВЫЙ РЫНОК\nЛЕТО" => "FRUIT MARKET\nSUMMER",
                "ГОРОДСКОЙ САД" => "CITY GARDEN", "16 АВГУСТА" => "16 AUGUST", _ => null
            };
            if (label != null) (editor ??= new EditorSession(doc)).SetText(layer, style with { Text = label });
        }
        return doc;
    }

    internal void SecondPoster(Document snapshot, string name)
    {
        var next = ProjectFile.Load(PathOf("01-start.lk"));
        Resource = snapshot;
        ResourceName = name;
        var doc = Editor.Document;
        Editor.Apply("Second poster", () =>
        {
            doc.Width = next.Width;
            doc.Height = next.Height;
            doc.Layers.Clear();
            doc.Layers.AddRange(next.Layers);
            doc.SetActive(null);
        });
    }

    internal Layer? Find(string name) => Editor.Document.AllLayers().FirstOrDefault(l => l.Name == name);
    internal Layer? Effect(SceneDepthKind kind) => Editor.Document.Layers.FirstOrDefault(l => l.SceneDepth?.Kind == kind);
    internal Layer? LayoutGroup => Editor.Document.Layers.FirstOrDefault(l => l.AutoLayout != null);
    internal bool Selected(string name) => Find(name) is { } layer && Editor.Document.SelectedLayerIds.Contains(layer.Id);

    internal bool Matches(SKRectI frame, SKRectI goal)
    {
        int dx = goal.Width / 4, dy = goal.Height / 5;
        return Math.Abs(frame.Left - goal.Left) <= dx && Math.Abs(frame.Top - goal.Top) <= dy &&
            Math.Abs(frame.Right - goal.Right) <= dx && Math.Abs(frame.Bottom - goal.Bottom) <= dy;
    }

    internal bool MaskMatches(SKRectI target)
    {
        if (Editor.Selection is not { } mask || target.MidX >= mask.Width || target.MidY >= mask.Height) return false;
        // SelectionMask bitmaps are immutable. Avoid rescanning a megapixel on every guide tick.
        if (lastSelection != mask)
        {
            lastSelection = mask;
            lastBounds = SelectionMask.Bounds(mask);
        }
        return Matches(lastBounds, target) && mask.GetPixel(target.MidX, target.MidY).Alpha > 100;
    }

    internal void UseSelection(SKRectI target)
    {
        var mask = SelectionMask.FromRect(Editor.Document.Width, Editor.Document.Height, target);
        if (Editor.Selection is { } current && current.GetPixelSpan().SequenceEqual(mask.GetPixelSpan()))
            mask.Dispose();
        else Editor.Select(mask, SelectionMode.Replace, "Rectangular Marquee");
    }

    internal int PaintAmount()
    {
        var mask = Find("Чёрно-белое фото")?.Mask;
        if (mask == null) return 0;
        var span = mask.GetPixelSpan();
        int sum = 0;
        for (int y = mask.Height * 48 / 100; y < mask.Height * 63 / 100; y += 2)
            for (int x = mask.Width * 41 / 100; x < mask.Width * 61 / 100; x += 2)
                sum += 255 - span[y * mask.RowBytes + x];
        return sum;
    }
}
