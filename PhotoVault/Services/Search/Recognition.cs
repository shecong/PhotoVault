using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Small;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PhotoVault;

sealed class Recognition : IDisposable
{
    const int Side = 224;
    readonly InferenceSession? model;
    readonly Dictionary<string, int> vocab = new();
    readonly Lazy<PaddleOcrAll> ocr = new(() => PaddleOcrAll.LoadAsync(ChineseV6SmallModels.Default,
        new PaddleOcrOptions
        {
            Detector = new() { Backend = OcrBackend.Cpu },
            Classifier = new() { Backend = OcrBackend.Cpu },
            Recognizer = new() { Backend = OcrBackend.Cpu }
        }).GetAwaiter().GetResult());

    public Recognition()
    {
        if (!RuntimeAssets.ClipAvailable) return;
        // Verify the optional external model before ONNX Runtime parses it. The bundled
        // model is always used in the standard build, regardless of adjacent files.
        using var external = RuntimeAssets.IsLite ? File.OpenRead(RuntimeAssets.ModelPath) : null;
        if (external != null && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(external)) !=
            "A2C2849329EAFB24100ACEC5A9421A39F8CB445296444C5C98855B69E5E7A751")
            throw new InvalidDataException("外置画面模型校验失败，请检查 Models 目录。");
        var dir = Path.Combine(RuntimeAssets.DirectoryPath, "Models");
        int i = 0;
        foreach (string word in File.ReadLines(Path.Combine(dir, "vocab.txt"))) vocab.TryAdd(word, i++);
        using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        model = new(RuntimeAssets.ModelPath, options);
    }

    // Chinese BERT WordPiece, with space for CLS and SEP in the 52-token context.
    long[] Tokenize(string text)
    {
        List<long> ids = [vocab["[CLS]"]];
        foreach (Match match in Regex.Matches(text.ToLowerInvariant(), @"[a-z0-9]+|[^\s]"))
        {
            var word = match.Value;
            var start = 0;
            while (start < word.Length && ids.Count < 51)
            {
                var end = word.Length;
                int id = vocab["[UNK]"];
                while (end > start)
                {
                    if (vocab.TryGetValue((start == 0 ? "" : "##") + word[start..end], out var piece))
                    { id = piece; break; }
                    end--;
                }
                ids.Add(id);
                start = end == start ? word.Length : end;
            }
            if (ids.Count == 51) break;
        }
        ids.Add(vocab["[SEP]"]);
        return ids.ToArray();
    }

    float[] Encode(string? query, float[] rgb)
    {
        var ids = Tokenize(query ?? "图");
        var inputs = new[]
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids, [1, ids.Length])),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(Enumerable.Repeat(1L, ids.Length).ToArray(), [1, ids.Length])),
            NamedOnnxValue.CreateFromTensor("pixel_values", new DenseTensor<float>(rgb, [1, 3, Side, Side]))
        };
        using var output = model!.Run(inputs, new[] { query == null ? "image_embeds" : "text_embeds" });
        var vector = output.Single().AsTensor<float>().ToArray();
        var length = MathF.Sqrt(vector.Sum(x => x * x));
        if (vector.Length != 512 || !(length > 0)) throw new InvalidDataException("无效的模型输出");
        for (int i = 0; i < vector.Length; i++) vector[i] /= length;
        return vector;
    }

    public float[] Query(string text) => model == null ? [] : Encode(text[..Math.Min(256, text.Length)], new float[3 * Side * Side]);

    static byte[] Bgr(Bitmap image, out int stride)
    {
        var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            stride = data.Stride;
            byte[] bgr = new byte[stride * image.Height];
            Marshal.Copy(data.Scan0, bgr, 0, bgr.Length);
            return bgr;
        }
        finally { image.UnlockBits(data); }
    }

    public Features Analyze(byte[] bytes, CancellationToken ct)
    {
        using var image = Images.Decode(bytes, 1600, default).Item1;
        float[] vector = model == null ? [] : EncodeImage(image, ct);
        ct.ThrowIfCancellationRequested();
        var text = ocr.Value.Run(Bgr(image, out int stride), image.Width, image.Height, stride).Text;
        return new(Compact(text), vector);
    }

    float[] EncodeImage(Bitmap image, CancellationToken ct)
    {
        using var resized = new Bitmap(Side, Side);
        using (var g = Graphics.FromImage(resized))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(image, 0, 0, Side, Side);
        }
        var pixel = Bgr(resized, out var pitch);
        float[] mean = [0.48145466f, 0.4578275f, 0.40821073f], std = [0.26862954f, 0.26130258f, 0.27577711f];
        var rgb = new float[3 * Side * Side];
        for (int c = 0; c < 3; c++)
            for (int y = 0; y < Side; y++)
                for (int x = 0; x < Side; x++)
                    rgb[(c * Side + y) * Side + x] = (pixel[y * pitch + 3 * x + 2 - c] / 255f - mean[c]) / std[c];
        ct.ThrowIfCancellationRequested();
        return Encode(null, rgb);
    }
    public static string Compact(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
    public void Dispose()
    {
        if (ocr.IsValueCreated) ocr.Value.Dispose();
        model?.Dispose();
    }
}
