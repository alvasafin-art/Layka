using Layka.AI;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class AiVariantMembershipTests
{
    [Fact]
    public void NamedVariantsKeepTheirSettingsAndSupportUndoableExtractionAndCleanup()
    {
        var session = EditorSession.NewCanvas(32, 32, SKColors.White);
        var info = new AiGeneration(AiGeneration.ShortTitle("Красный\n  чайник"), "Test model", 10);
        var results = session.InsertAiOutput(AiTaskKind.ImageEdit,
            [new("A", Pixels.NewColor(8, 8)), new("B", Pixels.NewColor(8, 8))], variants: true, generation: info);
        var group = session.AiVariantGroup!;
        Assert.True(group.Collapsed);
        Assert.Equal("Красный чайник", group.Name);
        Assert.Equal("Красный чайник · 2", results[1].Name);
        var foreign = Layer.Raster("note", Pixels.NewColor(1, 1));
        group.Children.Add(foreign);
        session.SelectAiVariant(group, 1);
        using var stream = new MemoryStream();
        ProjectFile.Write(session.Document, stream);
        stream.Position = 0;
        var saved = ProjectFile.Read(stream);
        Assert.Equal(info with { Seed = 11 }, saved.Find(results[1].Id)!.Generation);
        Assert.True(saved.Find(group.Id)!.Collapsed);
        session.KeepAiVariant(group, results[1]);
        Assert.Same(results[1], Assert.Single(group.AiVariants()));
        Assert.Contains(foreign, group.Children);
        session.Undo();
        group = session.AiVariantGroup!;
        Assert.Equal(2, group.AiVariants().Count);
        session.ExtractAiVariant(group, group.AiVariants()[1]);
        Assert.Equal(results[1].Id, session.ActiveLayer!.Id);
        Assert.Single(group.AiVariants());
        Assert.True(session.ActiveLayer.Visible);
        Assert.Same(session.ActiveLayer, session.Document.Layers[^1]);
        session.Undo();
        Assert.Equal(2, session.AiVariantGroup!.AiVariants().Count);
    }

    [Fact]
    public void EditingAnExpandedFolderPlacesVariantsBesideItWithoutChangingItsDisclosure()
    {
        var session = EditorSession.NewCanvas(32, 32, SKColors.White);
        var source = Layer.Group("Photos");
        session.Document.InsertAboveActive(source);
        session.InsertAiOutput(AiTaskKind.GenerativeFill, [new("A", Pixels.NewColor(8, 8))], variants: true);
        Assert.Empty(source.Children);
        Assert.False(source.Collapsed);
        Assert.Same(session.AiVariantGroup, session.Document.Layers[^1]);
    }

    [Fact]
    public void OlderLaykaProjectsRecoverRecognizableVariants()
    {
        var document = new Document(32, 32);
        var group = Layer.Group("AI Image Edit");
        group.Tags.Add("ai-variants");
        var result = Layer.Raster("AI Image Edit 1", Pixels.NewColor(8, 8));
        result.Tags.Add("ai-generated");
        var foreignImage = Layer.Raster("AI Generate Image", Pixels.NewColor(8, 8));
        foreignImage.Tags.Add("ai-generated");
        var ordinary = Layer.Raster("AI Image Edit 2", Pixels.NewColor(8, 8));
        group.Children.AddRange([result, foreignImage, ordinary]);
        document.Layers.Add(group);
        var directory = Directory.CreateTempSubdirectory("layka-variants-");
        var path = Path.Combine(directory.FullName, "project" + ProjectFile.Extension);
        try
        {
            ProjectFile.Save(document, path);
            var reopened = ProjectFile.Load(path).Layers.Single();
            Assert.Equal(result.Id, Assert.Single(reopened.AiVariants()).Id);
            Assert.All(reopened.Children, layer => Assert.True(layer.Visible));
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    [Fact]
    public void SwitchingRepeatingAndSavingPreserveUnregisteredChildren()
    {
        var session = EditorSession.NewCanvas(32, 32, SKColors.White);
        var first = session.InsertAiOutput(AiTaskKind.ImageEdit,
            [new("First", Pixels.NewColor(8, 8)), new("Second", Pixels.NewColor(8, 8))], variants: true);
        var group = session.AiVariantGroup!;
        session.InsertAiOutput(AiTaskKind.GenerateImage, [new("Separate AI output", Pixels.NewColor(4, 4))], atTop: true);
        var unrelated = session.ActiveLayer!;
        session.MoveLayers([unrelated], first[1], LayerDrop.Below);
        Assert.Equal(first[1], group.Children[2]);

        session.SelectAiVariant(group, first[1].Id);
        Assert.False(first[0].Visible);
        Assert.True(first[1].Visible);
        Assert.True(unrelated.Visible);
        var repeated = session.InsertAiOutput(AiTaskKind.ImageEdit, [new("Repeated", Pixels.NewColor(8, 8))],
            variants: true, appendTo: group.Id);
        Assert.False(first[1].Visible);
        Assert.True(unrelated.Visible);
        var expected = first.Concat(repeated).Select(layer => layer.Id).ToArray();

        using var stream = new MemoryStream();
        ProjectFile.Write(session.Document, stream);
        stream.Position = 0;
        var reopened = new EditorSession(ProjectFile.Read(stream));
        Assert.Equal(expected, reopened.AiVariantGroup!.AiVariants().Select(layer => layer.Id));
        Assert.True(reopened.Document.Find(unrelated.Id)!.Visible);

        session.Undo();
        Assert.True(session.Document.Find(first[1].Id)!.Visible);
        Assert.True(session.Document.Find(unrelated.Id)!.Visible);
        session.Redo();
        Assert.Equal(expected, session.AiVariantGroup!.AiVariants().Select(layer => layer.Id));
    }

    [Fact]
    public void CopyingAGroupRemapsMembershipAndMovingAVariantOutRemovesIt()
    {
        var session = EditorSession.NewCanvas(32, 32, SKColors.White);
        var variants = session.InsertAiOutput(AiTaskKind.ImageEdit,
            [new("First", Pixels.NewColor(8, 8)), new("Second", Pixels.NewColor(8, 8))], variants: true);
        var group = session.AiVariantGroup!;
        var variant = variants[1];
        session.SelectLayer(variant.Id);
        session.DuplicateSelectedLayers();
        var layerCopy = session.ActiveLayer!;
        Assert.False(group.ContainsAiVariant(layerCopy.Id));

        session.SelectLayer(group.Id);
        session.DuplicateSelectedLayers();
        var copy = session.AiVariantGroup!;
        Assert.Equal(copy.Children.Take(2), copy.AiVariants());
        Assert.DoesNotContain(copy.AiVariants(), layer => variants.Any(original => original.Id == layer.Id));

        session.MoveLayers([variant], null, LayerDrop.Above);
        Assert.False(group.ContainsAiVariant(variant.Id));
        session.MoveLayers([variant], group, LayerDrop.Into);
        Assert.Single(group.AiVariants());
        session.Undo();
        session.Undo();
        Assert.Equal(variants.Select(layer => layer.Id), session.Document.Find(group.Id)!.AiVariants().Select(layer => layer.Id));
    }
}
