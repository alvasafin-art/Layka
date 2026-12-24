namespace Layka.Vision;

public sealed record PromptModelFile(string Id, string Name, string File, string Sha256, long Bytes, string Source, string Url)
    : OnnxModel(Id, Name, File, Sha256, Bytes, "Apache-2.0", Name + " authors", Source, Url);
public sealed record PromptModel(string Name, PromptModelFile Encoder, PromptModelFile Decoder);

public static class PromptModels
{
    public static PromptModel MobileSam { get; } = new("MobileSAM INT8",
        new("mobile-sam-encoder-int8", "MobileSAM INT8 encoder", "mobile-sam-encoder-int8.onnx",
            "172ddd5320be132dd2081fc516d43d398b004607c0a89f64b59f2b34ddde3a32", 11242614,
            "https://github.com/ChaoningZhang/MobileSAM", LocalSelectionModels.Download + "mobile-sam-encoder-int8.onnx"),
        new("mobile-sam-decoder-int8", "MobileSAM INT8 decoder", "mobile-sam-decoder-int8.onnx",
            "f3e64817237ed8b7018e7240dda0ca08d904e55b57920712c07021983dd15880", 4443780,
            "https://github.com/ChaoningZhang/MobileSAM", LocalSelectionModels.Download + "mobile-sam-decoder-int8.onnx"));
}
