using System.Net;
using System.Text;
using System.Text.Json;
using Layka.AI;
using Layka.App.AI;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

/// <summary>Request shapes and response parsing for editable SVG output through Gemini transports.</summary>
public class GeminiSvgResponseTests
{
    private const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" width="64" height="48" viewBox="0 0 64 48"><rect x="4" y="6" width="20" height="18" fill="#336699"/></svg>""";
    private const string OtherSvg = """<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32"><circle cx="16" cy="16" r="10" fill="gold"/></svg>""";

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Base64(string text) => Convert.ToBase64String(Bytes(text));

    private static string RasterPng(int width = 6, int height = 4)
    {
        using var bitmap = Pixels.NewColor(width, height);
        bitmap.Erase(SKColors.CornflowerBlue);
        return Convert.ToBase64String(DirectImageEdit.EncodePng(bitmap));
    }

    private static JsonElement Response(params object[] parts) =>
        JsonSerializer.SerializeToElement(new { candidates = new[] { new { content = new { parts } } } });

    private static byte[] ReadSvg(JsonElement response, AiTaskKind? task = AiTaskKind.GenerateSvg)
    {
        using var result = GeminiImageApi.ReadResult(response, task);
        return result.Svg ?? throw new InvalidOperationException("The response did not yield an SVG source.");
    }

    private static string SvgFromParts(params object[] parts) => Encoding.UTF8.GetString(ReadSvg(Response(parts)));

    // ---- Requests ---------------------------------------------------------------------------

    [Fact]
    public void Generate_svg_content_request_asks_for_text_and_image_modalities()
    {
        var contract = new DirectImageContract(DirectImageProtocol.GeminiContent, Svg: true);
        var settings = new Dictionary<string, object?>
        {
            [NanoBanana.ThinkingSetting] = "MEDIUM",
            ["apiQuality"] = "2K"
        };
        var request = GeminiImageApi.CreateContentRequest(NanoBanana.Model3, contract, AiTaskKind.GenerateSvg,
            "Draw a sign", 1024, 1024, null, settings);
        var config = request["generationConfig"]!;
        Assert.Equal(["TEXT", "IMAGE"], config["responseModalities"]!.AsArray().Select(value => value!.GetValue<string>()));
        Assert.Equal("SVG_LAYERING", config["imageConfig"]!["task"]!.GetValue<string>());
        Assert.Equal("2K", config["imageConfig"]!["imageSize"]!.GetValue<string>());
        Assert.Equal("1:1", config["imageConfig"]!["aspectRatio"]!.GetValue<string>());
        Assert.Equal("user", request["contents"]![0]!["role"]!.GetValue<string>());

        var image = GeminiImageApi.CreateContentRequest(NanoBanana.Model3,
            new DirectImageContract(DirectImageProtocol.GeminiContent), AiTaskKind.GenerateImage, "A leaf", 1024, 1024, null, null);
        Assert.Equal(["IMAGE"], image["generationConfig"]!["responseModalities"]!.AsArray().Select(value => value!.GetValue<string>()));
        Assert.Null(image["generationConfig"]!["imageConfig"]!["task"]);
    }

    [Fact]
    public void Generate_svg_interactions_request_asks_for_svg_without_png_or_search_tools()
    {
        var settings = new Dictionary<string, object?>
        {
            [NanoBanana.ThinkingSetting] = "HIGH",
            [GeminiImageProfile.WebSearchSetting] = true,
            [GeminiImageProfile.ImageSearchSetting] = true,
            ["apiQuality"] = "Auto"
        };
        var request = GeminiImageApi.CreateRequest(NanoBanana.Model3, AiTaskKind.GenerateSvg, "Draw a sign",
            2048, 2048, new DirectImageFiles([[1]]), settings);
        var output = request["response_format"]!.AsObject();
        Assert.Equal("image", output["type"]!.GetValue<string>());
        Assert.Equal("image/svg+xml", output["mime_type"]!.GetValue<string>());
        Assert.Equal("2K", output["image_size"]!.GetValue<string>());
        Assert.False(output.ContainsKey("background"));
        Assert.False(output.ContainsKey("aspect_ratio"));
        var generation = request["generation_config"]!;
        Assert.Equal("svg_layering", generation["image_config"]!["task"]!.GetValue<string>());
        Assert.Equal("high", generation["thinking_level"]!.GetValue<string>());
        Assert.Equal(["text", "image"], request["response_modalities"]!.AsArray().Select(value => value!.GetValue<string>()));
        Assert.Null(request["tools"]);
        Assert.Equal(2, request["input"]!.AsArray().Count);

        var png = GeminiImageApi.CreateRequest(NanoBanana.Model3, AiTaskKind.GenerateImage, "A leaf", 1024, 1024, null, null);
        Assert.Equal("image/png", png["response_format"]!["mime_type"]!.GetValue<string>());
        Assert.Equal("1:1", png["response_format"]!["aspect_ratio"]!.GetValue<string>());
        Assert.Null(png["generation_config"]!["image_config"]);
        Assert.Null(png["response_modalities"]);
    }

    [Fact]
    public async Task Interactions_request_sends_svg_mime_and_reads_an_outputs_media_block()
    {
        var svgBytes = Bytes(Svg);
        var reply = JsonSerializer.Serialize(new
        {
            id = "interaction-fixture",
            status = "completed",
            outputs = new[] { new { type = "image", mime_type = "image/svg+xml", data = Convert.ToBase64String(svgBytes) } }
        });
        using var handler = new CaptureHandler(reply);
        using var client = new HttpClient(handler);
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "",
            "https://generativelanguage.googleapis.com/v1beta", NanoBanana.Model3) { Task = AiTaskKind.GenerateSvg };
        var token = TestContext.Current.CancellationToken;
        using var result = await generator.RunGeminiAsync(AiTaskKind.GenerateSvg, "Draw a sign", 128, 128, null, null,
            token, draftKey: "fixture", transport: client);
        Assert.Equal(svgBytes, result.Svg);
        Assert.Empty(result.Images);
        Assert.NotNull(handler.Address);
        Assert.EndsWith("/interactions", handler.Address.AbsolutePath, StringComparison.Ordinal);
        using var request = JsonDocument.Parse(handler.Body!);
        var root = request.RootElement;
        Assert.Equal(NanoBanana.Model3, root.GetProperty("model").GetString());
        Assert.Equal("image/svg+xml", root.GetProperty("response_format").GetProperty("mime_type").GetString());
        Assert.Equal("svg_layering",
            root.GetProperty("generation_config").GetProperty("image_config").GetProperty("task").GetString());
        Assert.Equal(new[] { "text", "image" },
            root.GetProperty("response_modalities").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.False(root.TryGetProperty("tools", out _));
    }

    // ---- Inline SVG parts -------------------------------------------------------------------

    [Fact]
    public void Inline_svg_in_candidate_parts_is_returned_as_written()
    {
        using var result = GeminiImageApi.ReadResult(Response(
            new { inlineData = new { mimeType = "image/svg+xml", data = Base64(Svg) } }), AiTaskKind.GenerateSvg);
        Assert.Equal(Bytes(Svg), result.Svg);
        Assert.Empty(result.Images);
    }

    [Theory]
    [InlineData("image/svg+xml")]
    [InlineData("IMAGE/SVG+XML; charset=utf-8")]
    public void Inline_svg_accepts_snake_case_fields_and_media_type_parameters(string mime)
    {
        Assert.Equal(Svg, SvgFromParts(new { inline_data = new { mime_type = mime, data = Base64(Svg) } }));
    }

    [Theory]
    [InlineData("""{"steps":[{"type":"model_output","content":[{"type":"image","mime_type":"image/svg+xml","data":"DATA"}]}]}""")]
    [InlineData("""{"steps":[{"type":"model_output","content":{"type":"image","mime_type":"image/svg+xml","data":"DATA"}}]}""")]
    [InlineData("""{"outputs":[{"type":"image","mime_type":"image/svg+xml","data":"DATA"}]}""")]
    [InlineData("""{"outputs":[{"type":"model_output","content":[{"type":"image","mime_type":"image/svg+xml","data":"DATA"}]}]}""")]
    [InlineData("""{"outputs":{"primary":{"type":"image","mime_type":"image/svg+xml","data":"DATA"}}}""")]
    [InlineData("""{"outputs":{"media":[{"type":"image","mime_type":"image/svg+xml","data":"DATA"}]}}""")]
    [InlineData("""{"outputs":{"media":{"content":{"type":"image","mime_type":"image/svg+xml","data":"DATA"}}}}""")]
    [InlineData("""{"content":{"parts":[{"inlineData":{"mimeType":"image/svg+xml","data":"DATA"}}]}}""")]
    [InlineData("""{"parts":[{"inline_data":{"mime_type":"image/svg+xml","data":"DATA"}}]}""")]
    public void Inline_svg_is_found_in_steps_outputs_and_top_level_content(string payload)
    {
        using var document = JsonDocument.Parse(payload.Replace("DATA", Base64(Svg), StringComparison.Ordinal));
        Assert.Equal(Bytes(Svg), ReadSvg(document.RootElement));
    }

    [Theory]
    [InlineData("<html xmlns=\"http://www.w3.org/1999/xhtml\"><svg/></html>")]
    [InlineData("<svg xmlns=\"http://example.com/not-svg\"/>")]
    [InlineData("<svg><rect></svg>")]
    [InlineData("<svg")]
    [InlineData("not markup")]
    public void Inline_svg_must_be_a_well_formed_svg_document(string invalid)
    {
        var error = Assert.Throws<InvalidDataException>(() => ReadSvg(Response(
            new { inlineData = new { mimeType = "image/svg+xml", data = Base64(invalid) } })));
        Assert.Equal(Locale.T("The provider returned an invalid SVG source."), error.Message);
    }

    [Fact]
    public void Inline_svg_rejects_invalid_base64_and_entities()
    {
        var expected = Locale.T("The provider returned an invalid SVG source.");
        Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => ReadSvg(Response(
            new { inlineData = new { mimeType = "image/svg+xml", data = "***not base64***" } }))).Message);
        // External or custom entities are not part of an SVG response and must not be resolved.
        var entity = "<!DOCTYPE svg [<!ENTITY x \"y\">]><svg>&x;</svg>";
        Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => ReadSvg(Response(
            new { inlineData = new { mimeType = "image/svg+xml", data = Base64(entity) } }))).Message);
    }

    // ---- Tool and function calls ------------------------------------------------------------

    [Theory]
    [InlineData("""{"toolCall":{"args":{"svg_code":SVG}}}""")]
    [InlineData("""{"toolCall":{"args":{"svg":SVG}}}""")]
    [InlineData("""{"tool_call":{"args":{"svg_code":SVG}}}""")]
    [InlineData("""{"tool_call":{"args":{"svg":SVG}}}""")]
    [InlineData("""{"functionCall":{"args":{"svg_code":SVG}}}""")]
    [InlineData("""{"functionCall":{"args":{"svg":SVG}}}""")]
    [InlineData("""{"function_call":{"args":{"svg_code":SVG}}}""")]
    [InlineData("""{"function_call":{"args":{"svg":SVG}}}""")]
    public void Tool_and_function_call_arguments_in_candidates_deliver_the_svg(string template)
    {
        using var partDocument = JsonDocument.Parse(template.Replace("SVG", JsonSerializer.Serialize(Svg), StringComparison.Ordinal));
        var part = partDocument.RootElement.Clone();
        using var document = JsonDocument.Parse(
            """{"candidates":[{"content":{"parts":[PART]}}]}""".Replace("PART", part.GetRawText(), StringComparison.Ordinal));
        Assert.Equal(Bytes(Svg), ReadSvg(document.RootElement));
    }

    [Theory]
    [InlineData("""{"type":"tool_call","arguments":{"svg_code":SVG}}""")]
    [InlineData("""{"type":"tool_call","tool_call":{"args":{"svg":SVG}}}""")]
    [InlineData("""{"type":"function_call","args":{"svg_code":SVG}}""")]
    [InlineData("""{"type":"function_call","function_call":{"arguments":{"svg":SVG}}}""")]
    [InlineData("""{"type":"tool_call","arguments":STRING_ARGUMENTS}""")]
    [InlineData("""{"type":"model_output","content":[{"type":"function_call","args":{"svg_code":SVG}}]}""")]
    [InlineData("""{"type":"model_output","content":[{"type":"tool_call","arguments":{"svg":SVG}}]}""")]
    public void Tool_and_function_calls_in_steps_deliver_the_svg(string template)
    {
        var serialized = JsonSerializer.Serialize(Svg);
        var arguments = JsonSerializer.Serialize(JsonSerializer.Serialize(new { svg_code = Svg }));
        var step = template
            .Replace("SVG", serialized, StringComparison.Ordinal)
            .Replace("STRING_ARGUMENTS", arguments, StringComparison.Ordinal);
        using var document = JsonDocument.Parse($$"""{"steps":[{{step}}]}""");
        Assert.Equal(Bytes(Svg), ReadSvg(document.RootElement));
    }

    [Fact]
    public void Text_inside_interactions_steps_delivers_the_svg()
    {
        var fenced = JsonSerializer.SerializeToElement(new
        {
            steps = new object[]
            {
                new { type = "model_output", content = new object[] { new { type = "text", text = "Here is the artwork:\n\n```svg\n" + Svg + "\n```" } } }
            }
        });
        Assert.Equal(Bytes(Svg), ReadSvg(fenced));
        var raw = JsonSerializer.SerializeToElement(new
        {
            steps = new object[]
            {
                new { type = "model_output", content = new object[] { new { type = "text", text = Svg } } }
            }
        });
        Assert.Equal(Bytes(Svg), ReadSvg(raw));
        var stringContent = JsonSerializer.SerializeToElement(new
        {
            steps = new object[] { new { type = "model_output", content = OtherSvg } }
        });
        Assert.Equal(Bytes(OtherSvg), ReadSvg(stringContent));
    }

    [Fact]
    public void Alternative_outputs_and_content_containers_deliver_calls_and_text()
    {
        Assert.Equal(Bytes(Svg), ReadSvg(JsonSerializer.SerializeToElement(new
        {
            content = new { parts = new[] { new { functionCall = new { args = new { svg_code = Svg } } } } }
        })));
        Assert.Equal(Bytes(Svg), ReadSvg(JsonSerializer.SerializeToElement(new
        {
            parts = new object[] { new { functionCall = new { args = new { svg = Svg } } } }
        })));
        Assert.Equal(Bytes(Svg), ReadSvg(JsonSerializer.SerializeToElement(new
        {
            content = new object[] { new { type = "text", text = Svg } }
        })));
        Assert.Equal(Bytes(Svg), ReadSvg(JsonSerializer.SerializeToElement(new { content = Svg })));
        Assert.Equal(Bytes(Svg), ReadSvg(JsonSerializer.SerializeToElement(new
        {
            outputs = new object[] { new { type = "function_call", arguments = new { svg_code = Svg } } }
        })));
    }

    [Theory]
    [InlineData("<html xmlns=\"http://www.w3.org/1999/xhtml\"><svg/></html>")]
    [InlineData("<html/>")]
    [InlineData("<svg xmlns=\"http://example.com/not-svg\"/>")]
    [InlineData("<svg><rect></svg>")]
    [InlineData("<svg")]
    [InlineData("<!DOCTYPE svg [<!ENTITY x \"y\">]><svg>&x;</svg>")]
    [InlineData("  ")]
    public void Tool_call_svg_must_be_a_well_formed_svg_document(string invalid)
    {
        var error = Assert.Throws<InvalidDataException>(() => ReadSvg(Response(
            new { functionCall = new { args = new { svg_code = invalid } } })));
        Assert.Equal(Locale.T("The provider returned an invalid SVG source."), error.Message);
    }

    [Fact]
    public void Tool_call_prefers_svg_code_and_falls_back_to_svg_when_empty()
    {
        Assert.Equal(Svg, SvgFromParts(new { toolCall = new { args = new { svg_code = Svg, svg = OtherSvg } } }));
        Assert.Equal(Svg, SvgFromParts(new { toolCall = new { args = new { svg_code = "", svg = Svg } } }));
    }

    // ---- Text fragments ---------------------------------------------------------------------

    [Fact]
    public void Raw_svg_inside_text_is_extracted_without_surrounding_prose()
    {
        Assert.Equal(Svg, SvgFromParts(new { text = "Sure — here is the editable artwork:\n\n" + Svg + "\n\nLet me know if you want changes." }));
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("xml")]
    [InlineData("SVG")]
    [InlineData("XML")]
    public void Fenced_svg_and_xml_blocks_are_extracted(string language)
    {
        var text = "Here is the result:\r\n\r\n  ```" + language + "\r\n" + Svg + "\r\n```\r\nDone.";
        Assert.Equal(Svg, SvgFromParts(new { text }));
    }

    [Fact]
    public void Fenced_xml_may_keep_its_declaration_and_leading_whitespace()
    {
        var text = "```xml\n  <?xml version=\"1.0\" encoding=\"UTF-8\"?>\n  " + Svg + "\n```";
        Assert.Equal(Svg, SvgFromParts(new { text }));
    }

    [Fact]
    public void Nested_svg_elements_are_kept_as_part_of_the_outer_svg()
    {
        var nested = """<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100"><svg x="10" y="10" width="20" height="20"><rect width="5" height="5"/></svg><circle cx="50" cy="50" r="10"/></svg>""";
        Assert.Equal(nested, SvgFromParts(new { text = "Result:\n" + nested }));
    }

    [Fact]
    public void Prose_that_mentions_svg_does_not_hide_the_real_fragment()
    {
        var text = "Return the artwork as <svg> markup. Here it is:\n" + Svg + "\nThat is all.";
        Assert.Equal(Svg, SvgFromParts(new { text }));
    }

    [Fact]
    public void A_literal_svg_string_inside_cdata_does_not_confuse_fragment_matching()
    {
        var svg = """<svg xmlns="http://www.w3.org/2000/svg"><style><![CDATA[.icon::after { content: "<svg>"; }]]></style><rect width="8" height="8" fill="teal"/></svg>""";
        Assert.Equal(svg, SvgFromParts(new { text = "```svg\n" + svg + "\n```" }));
    }

    [Fact]
    public void A_self_closing_svg_root_is_a_complete_fragment()
    {
        Assert.Equal("<svg/>", SvgFromParts(new { text = "Use <svg/> for now." }));
    }

    [Fact]
    public void A_fenced_block_is_preferred_over_an_example_mentioned_in_prose()
    {
        var text = "For example, the tag is <svg> and the closing tag is </svg>.\n\n```svg\n" + Svg + "\n```";
        Assert.Equal(Svg, SvgFromParts(new { text }));
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://example.com/not-svg\"><rect/></svg>")]
    [InlineData("<svg><rect></svg>")]
    [InlineData("<svg")]
    public void Text_that_only_contains_an_invalid_svg_is_not_treated_as_artwork(string invalid)
    {
        var error = Assert.Throws<InvalidDataException>(() => ReadSvg(Response(new { text = invalid })));
        Assert.Equal(Locale.T("The provider returned no SVG source."), error.Message);
    }

    // ---- Priority and conflicts -------------------------------------------------------------

    [Fact]
    public void Inline_svg_wins_over_calls_and_text()
    {
        var response = Response(
            new { functionCall = new { args = new { svg_code = Svg } } },
            new { text = "```svg\n" + Svg + "\n```" },
            new { inlineData = new { mimeType = "image/svg+xml", data = Base64(OtherSvg) } });
        Assert.Equal(Bytes(OtherSvg), ReadSvg(response));
    }

    [Fact]
    public void Calls_win_over_text()
    {
        var response = Response(
            new { functionCall = new { args = new { svg_code = Svg } } },
            new { text = "```svg\n" + OtherSvg + "\n```" });
        Assert.Equal(Bytes(Svg), ReadSvg(response));
        Assert.Equal(Svg, SvgFromParts(
            new { text = OtherSvg },
            new { functionCall = new { args = new { svg_code = Svg } } }));
    }

    [Fact]
    public void Raster_previews_do_not_block_svg_from_lower_tiers()
    {
        var png = RasterPng();
        var raster = new { inlineData = new { mimeType = "image/png", data = png } };
        Assert.Equal(Svg, SvgFromParts(raster, new { text = "```svg\n" + Svg + "\n```" }));
        Assert.Equal(Svg, SvgFromParts(raster, new { functionCall = new { args = new { svg_code = Svg } } }));
    }

    [Fact]
    public void Distinct_sources_within_one_tier_are_refused_but_identical_duplicates_are_accepted()
    {
        var expected = Locale.T("Expected one SVG source from the provider.");
        var inline = new { inlineData = new { mimeType = "image/svg+xml", data = Base64(Svg) } };
        var otherInline = new { inlineData = new { mimeType = "image/svg+xml", data = Base64(OtherSvg) } };
        var call = new { functionCall = new { args = new { svg_code = Svg } } };
        var otherCall = new { functionCall = new { args = new { svg_code = OtherSvg } } };

        Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => ReadSvg(Response(inline, otherInline))).Message);
        Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => ReadSvg(Response(call, otherCall))).Message);
        Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => ReadSvg(
            Response(new { text = Svg + "\nOr:\n" + OtherSvg }))).Message);

        Assert.Equal(Svg, SvgFromParts(inline, inline));
        Assert.Equal(Svg, SvgFromParts(call, call));
        Assert.Equal(Svg, SvgFromParts(new { text = Svg + "\n" + Svg }));
    }

    [Fact]
    public void Thought_parts_are_never_treated_as_artwork()
    {
        var thoughts = new object[]
        {
            new { thought = true, text = OtherSvg },
            new { type = "thought", text = OtherSvg },
            new { type = "thinking", inlineData = new { mimeType = "image/svg+xml", data = Base64(OtherSvg) } }
        };
        Assert.Equal(Svg, SvgFromParts([.. thoughts, new { text = "```svg\n" + Svg + "\n```" }]));

        var onlyThoughts = Response(thoughts);
        var error = Assert.Throws<InvalidDataException>(() => ReadSvg(onlyThoughts));
        Assert.Equal(Locale.T("The provider returned no SVG source."), error.Message);
    }

    // ---- Raster-only diagnostics ------------------------------------------------------------

    [Theory]
    [InlineData("en", "The selected provider returned a raster image instead of SVG. Choose a model that supports editable SVG output.")]
    [InlineData("ru", "Выбранный поставщик вернул растровое изображение вместо SVG. Выберите модель, которая поддерживает редактируемый SVG.")]
    public void Raster_only_svg_response_reports_that_the_provider_returned_a_raster(string language, string expected)
    {
        var previous = Locale.Language;
        try
        {
            Locale.Language = language;
            var png = RasterPng();
            var candidateError = Assert.Throws<InvalidDataException>(() => ReadSvg(Response(
                new { inlineData = new { mimeType = "image/png", data = png } })));
            Assert.Equal(expected, candidateError.Message);

            using var steps = JsonDocument.Parse($$"""{"steps":[{"type":"model_output","content":[{"type":"image","mime_type":"image/png","data":"{{png}}"}]}]}""");
            var stepError = Assert.Throws<InvalidDataException>(() => GeminiImageApi.ReadResult(steps.RootElement, AiTaskKind.GenerateSvg));
            Assert.Equal(expected, stepError.Message);

            using var outputs = JsonDocument.Parse($$"""{"outputs":[{"type":"image","mime_type":"image/png","data":"{{png}}"}]}""");
            var outputError = Assert.Throws<InvalidDataException>(() => GeminiImageApi.ReadResult(outputs.RootElement, AiTaskKind.GenerateSvg));
            Assert.Equal(expected, outputError.Message);

            // Raster preview plus non-SVG prose still names the actual problem.
            var prose = Assert.Throws<InvalidDataException>(() => ReadSvg(Response(
                new { inlineData = new { mimeType = "image/png", data = png } },
                new { text = "I rendered the sign instead of writing SVG source." })));
            Assert.Equal(expected, prose.Message);

            var empty = Assert.Throws<InvalidDataException>(() => ReadSvg(Response(new { text = "I cannot draw that." })));
            Assert.Equal(Locale.T("The provider returned no SVG source."), empty.Message);
        }
        finally
        {
            Locale.Language = previous;
        }
    }

    // ---- Size limits ------------------------------------------------------------------------

    [Fact]
    public void Oversized_svg_is_refused_in_inline_call_text_and_fenced_text_tiers()
    {
        var expected = Locale.T("Gemini returned an SVG that exceeds the response size limit.");
        var oversized = "<svg xmlns=\"http://www.w3.org/2000/svg\">" +
            new string(' ', SmartObjectSource.MaxOriginalSvgBytes) + "</svg>";
        Assert.True(Encoding.UTF8.GetByteCount(oversized) > SmartObjectSource.MaxOriginalSvgBytes);

        var inlineData = Convert.ToBase64String(Bytes(oversized));
        var inlineError = Assert.Throws<InvalidDataException>(() => ReadSvg(Response(
            new { inlineData = new { mimeType = "image/svg+xml", data = inlineData } })));
        Assert.Equal(expected, inlineError.Message);

        var callError = Assert.Throws<InvalidDataException>(() => ReadSvg(Response(
            new { functionCall = new { args = new { svg_code = oversized } } })));
        Assert.Equal(expected, callError.Message);

        var rawError = Assert.Throws<InvalidDataException>(() => ReadSvg(Response(new { text = oversized })));
        Assert.Equal(expected, rawError.Message);

        var fencedError = Assert.Throws<InvalidDataException>(() => ReadSvg(Response(
            new { text = "```svg\n" + oversized + "\n```" })));
        Assert.Equal(expected, fencedError.Message);
    }

    [Fact]
    public void Svg_at_the_size_limit_is_accepted_in_every_tier()
    {
        const string open = "<svg xmlns=\"http://www.w3.org/2000/svg\">";
        const string close = "</svg>";
        var exact = open + new string(' ', SmartObjectSource.MaxOriginalSvgBytes - open.Length - close.Length) + close;
        var bytes = Bytes(exact);
        Assert.Equal(SmartObjectSource.MaxOriginalSvgBytes, bytes.Length);

        using (var result = GeminiImageApi.ReadResult(Response(
            new { inlineData = new { mimeType = "image/svg+xml", data = Convert.ToBase64String(bytes) } }), AiTaskKind.GenerateSvg))
            Assert.Equal(bytes, result.Svg);
        using (var result = GeminiImageApi.ReadResult(Response(
            new { functionCall = new { args = new { svg_code = exact } } }), AiTaskKind.GenerateSvg))
            Assert.Equal(bytes, result.Svg);
        using (var result = GeminiImageApi.ReadResult(Response(new { text = exact }), AiTaskKind.GenerateSvg))
            Assert.Equal(bytes, result.Svg);
        using (var result = GeminiImageApi.ReadResult(Response(new { text = "```xml\n" + exact + "\n```" }), AiTaskKind.GenerateSvg))
            Assert.Equal(bytes, result.Svg);
    }

    // ---- Other tasks and raster compatibility ------------------------------------------------

    [Fact]
    public void Non_svg_tasks_ignore_svg_in_text_and_calls_and_only_collect_rasters()
    {
        var png = RasterPng(6, 4);
        var response = Response(
            new { inlineData = new { mimeType = "image/png", data = png } },
            new { text = "Here is an inline example: " + Svg },
            new { functionCall = new { args = new { svg_code = OtherSvg } } });
        foreach (var task in new AiTaskKind?[] { AiTaskKind.GenerateImage, AiTaskKind.DecomposeImage, AiTaskKind.ImageEdit, null })
        {
            using var result = GeminiImageApi.ReadResult(response, task);
            Assert.Null(result.Svg);
            var image = Assert.Single(result.Images);
            Assert.Equal((6, 4), (image.Width, image.Height));
        }
    }

    [Fact]
    public void Non_svg_tasks_do_not_succeed_with_only_svg_like_text_or_calls()
    {
        var response = Response(
            new { text = Svg },
            new { functionCall = new { args = new { svg_code = OtherSvg } } });
        foreach (var task in new AiTaskKind?[] { AiTaskKind.GenerateImage, AiTaskKind.DecomposeImage, null })
        {
            var error = Assert.Throws<InvalidDataException>(() => GeminiImageApi.ReadResult(response, task));
            Assert.Equal(Locale.T("Gemini returned no image."), error.Message);
        }
    }

    [Fact]
    public void Inline_svg_keeps_its_existing_meaning_for_other_tasks()
    {
        var response = Response(
            new { inlineData = new { mimeType = "image/svg+xml", data = Base64(Svg) } },
            new { inlineData = new { mimeType = "image/png", data = RasterPng(5, 3) } });
        using var result = GeminiImageApi.ReadResult(response, AiTaskKind.GenerateImage);
        Assert.Equal(Bytes(Svg), result.Svg);
        var image = Assert.Single(result.Images);
        Assert.Equal((5, 3), (image.Width, image.Height));
    }

    [Fact]
    public void Raster_images_are_collected_exactly_once_from_legacy_and_alternative_containers()
    {
        var png = RasterPng(6, 4);
        var payloads = new[]
        {
            """{"candidates":[{"content":{"parts":[{"inlineData":{"mimeType":"image/png","data":"DATA"}}]}}]}""",
            """{"steps":[{"type":"model_output","content":[{"type":"image","mime_type":"image/png","data":"DATA"}]}]}""",
            """{"outputs":[{"type":"image","mime_type":"image/png","data":"DATA"}]}""",
            """{"outputs":[{"type":"model_output","content":[{"type":"image","mime_type":"image/png","data":"DATA"}]}]}""",
            """{"content":{"parts":[{"inlineData":{"mimeType":"image/png","data":"DATA"}}]}}""",
            """{"content":[{"type":"image","mime_type":"image/png","data":"DATA"}]}"""
        };
        foreach (var template in payloads)
        {
            using var document = JsonDocument.Parse(template.Replace("DATA", png, StringComparison.Ordinal));
            using var result = GeminiImageApi.ReadResult(document.RootElement, AiTaskKind.DecomposeImage);
            var image = Assert.Single(result.Images);
            Assert.Equal((6, 4), (image.Width, image.Height));
            Assert.Null(result.Svg);
        }
    }

    [Fact]
    public void Separate_raster_parts_are_all_kept_even_when_their_data_is_identical()
    {
        var png = RasterPng(6, 4);
        var payload = """{"candidates":[{"content":{"parts":[{"inlineData":{"mimeType":"image/png","data":"DATA"}},{"inlineData":{"mimeType":"image/png","data":"DATA"}}]}}]}"""
            .Replace("DATA", png, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(payload);
        using var result = GeminiImageApi.ReadResult(document.RootElement, AiTaskKind.DecomposeImage);
        Assert.Equal(2, result.Images.Count);
        Assert.All(result.Images, image => Assert.Equal((6, 4), (image.Width, image.Height)));
        Assert.Null(result.Svg);
    }

    private sealed class CaptureHandler(string reply) : HttpMessageHandler
    {
        internal string? Body { get; private set; }
        internal Uri? Address { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Address = request.RequestUri;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(reply, Encoding.UTF8, "application/json")
            };
        }
    }
}
