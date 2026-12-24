namespace Layka.Vision;

internal sealed record SelectionModelFile(string Key, string DisplayName, string Filename, string Hash, long Size,
    string License, string Credit, string Homepage, string Download)
    : OnnxModel(Key, DisplayName, Filename, Hash, Size, License, Credit, Homepage, Download);

public static class LocalSelectionModels
{
    internal const string Download = "https://github.com/alvasafin-art/Layka/releases/download/models-selection-v1/";

    public static readonly OnnxModel Detail = new SelectionModelFile(
        "vitmatte-small-d646", "ViTMatte Small D646", "vitmatte-small-d646.onnx",
        "fc815b104a3df608a4bb7aee742537969b699c0f9d4fe356b732a44cdc50490e", 52312449,
        "Apache-2.0 (weights), MIT (project)", "Hust Vision Lab. ONNX export and FP16 storage by Layka",
        "https://huggingface.co/hustvl/vitmatte-small-distinctions-646", Download + "vitmatte-small-d646.onnx");

    public static OnnxModel[] Selection => [PromptModels.MobileSam.Encoder, PromptModels.MobileSam.Decoder, Detail];
    public static OnnxModel[] Background => [Matting, Detail];

    public static readonly OnnxModel Matting = new SelectionModelFile(
        "birefnet-v1-lite-matting", "BiRefNet V1 Lite Matting", "birefnet-v1-lite-matting.onnx",
        "7e17ba063a09305b3d7864a3207307c73dfa8d3778ac625a0145f117372608f3", 98957678,
        "MIT", "Zheng Peng and the BiRefNet authors", "https://huggingface.co/FixedSeed/lattice-vision/blob/05b78163725b64f55203468f26117cffd2d0de0b/LICENSE-BiRefNet-MIT.txt",
        "https://huggingface.co/FixedSeed/lattice-vision/resolve/05b78163725b64f55203468f26117cffd2d0de0b/birefnet-lite-matting-1024-fp16.onnx");

    public static readonly OnnxModel Openings = new RefinementModel(
        "birefnet-v2-lite-dis5k", "BiRefNet V2 Lite DIS5K FP16", "birefnet-v2-lite-dis5k-fp16.onnx",
        "e43369393a48ff4fd4d3ece9bc5fb42fab89a94777a2115787edae3b87891a31", 72118460,
        "MIT + Meta DINOv3 License", "Zheng Peng and the BiRefNet V2 authors; Meta DINOv3",
        "https://huggingface.co/ZhengPeng7/BiRefNet-V2_lite-DIS5K",
        "https://huggingface.co/ZhengPeng7/BiRefNet-V2_lite-DIS5K/resolve/467ee245366e9c8d7c3bc0cfb0e2b47ce7c4a0bd/onnx/model_fp16.onnx");
}
