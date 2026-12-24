namespace Layka.Vision;

public enum PromptModelKind { MobileSam, EfficientSamTi, EfficientSamS }
public sealed record PromptModelFile(string Id, string Name, string File, string Sha256, long Bytes, string Source, string Url)
    : OnnxModel(Id, Name, File, Sha256, Bytes, "Apache-2.0", Name + " authors", Source, Url);
public sealed record PromptModel(PromptModelKind Kind, string Name, PromptModelFile Encoder, PromptModelFile Decoder);

public static class PromptModels
{
    public static PromptModel EfficientSamS { get; } = new(PromptModelKind.EfficientSamS, "EfficientSAM S",
        new("efficient-sam-s-encoder", "EfficientSAM S encoder", "efficient_sam_vits_encoder.onnx", "4cacbb23c6903b1acf87f1d77ed806b840800c5fcd4ac8f650cbffed474b8896", 89558337, "https://github.com/yformer/EfficientSAM", "https://github.com/wkentaro/efficient-sam/releases/download/onnx-models-20231225/efficient_sam_vits_encoder.onnx"),
        new("efficient-sam-s-decoder", "EfficientSAM S decoder", "efficient_sam_vits_decoder.onnx", "4727baf23dacfb51d4c16795b2ac382c403505556d0284e84c6ff3d4e8e36f22", 16565728, "https://github.com/yformer/EfficientSAM", "https://github.com/wkentaro/efficient-sam/releases/download/onnx-models-20231225/efficient_sam_vits_decoder.onnx"));
    public static PromptModel MobileSam { get; } = new(PromptModelKind.MobileSam, "MobileSAM INT8",
        new("mobile-sam-encoder-int8", "MobileSAM INT8 encoder", "mobile-sam-encoder-int8.onnx",
            "172ddd5320be132dd2081fc516d43d398b004607c0a89f64b59f2b34ddde3a32", 11242614,
            "https://github.com/ChaoningZhang/MobileSAM", LocalSelectionModels.Download + "mobile-sam-encoder-int8.onnx"),
        new("mobile-sam-decoder-int8", "MobileSAM INT8 decoder", "mobile-sam-decoder-int8.onnx",
            "f3e64817237ed8b7018e7240dda0ca08d904e55b57920712c07021983dd15880", 4443780,
            "https://github.com/ChaoningZhang/MobileSAM", LocalSelectionModels.Download + "mobile-sam-decoder-int8.onnx"));
    public static PromptModel EfficientSamTi { get; } = new(PromptModelKind.EfficientSamTi, "EfficientSAM Ti",
        new("efficient-sam-ti-encoder", "EfficientSAM Ti encoder", "efficient_sam_vitt_encoder.onnx", "7a73ee65aa2c37237c89b4b18e73082f757ffb173899609c5d97a2bbd4ebb02d", 24799761, "https://github.com/yformer/EfficientSAM", "https://github.com/wkentaro/efficient-sam/releases/download/onnx-models-20231225/efficient_sam_vitt_encoder.onnx"),
        new("efficient-sam-ti-decoder", "EfficientSAM Ti decoder", "efficient_sam_vitt_decoder.onnx", "e1afe46232c3bfa3470a6a81c7d3181836a94ea89528aff4e0f2d2c611989efd", 16565728, "https://github.com/yformer/EfficientSAM", "https://github.com/wkentaro/efficient-sam/releases/download/onnx-models-20231225/efficient_sam_vitt_decoder.onnx"));
}
