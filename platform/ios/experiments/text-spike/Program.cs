using System.Text;
using Ome.Engine.Text;
using SkiaSharp;

namespace Ome.Platform.Ios.TextSpike;

/// <summary>
/// 最小验证：在一台 Windows 机器上、不启动 Godot，读一份真实中日文字体并出图。
/// </summary>
/// <remarks>
/// 两件事分开做，好让结论能各自站住：
/// (1) 引擎自己的 <see cref="OpenTypeFace"/> 读字体：家族名、字重、字形数、每个字符的字形覆盖（cmap）。
///     这是移植后真正会跑的那段托管代码。
/// (2) SkiaSharp 把同样的文本画成位图：证明「一台没有 GDI 的托管进程也能把中日文画出来」，
///     并顺带暴露字体是 CFF 轮廓还是 glyf 轮廓这类差异。
/// 它证明的是「字体文件可用 + 覆盖率够 + 托管栅格化能出图」，不证明 Godot TextServer 在 iOS 上的表现；
/// 后者只能在 GHA macOS 或真机上验。
/// </remarks>
internal static class Program
{
    /// <summary>待验证的文本：目标两款游戏的常用字、假名、拉丁与数字，外加标点。</summary>
    private const string Sample =
        "魔導巧殻　創刻の脈動\n"
        + "あいうえお　カタカナ　漢字変換\n"
        + "OPEN MAID ENGINE 0123\n"
        + "―、。「」（）…！？";

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        string fontPath = args.Length > 0 ? Path.GetFullPath(args[0]) : FindDefaultFont();
        string outputPath = Path.GetFullPath(args.Length > 1 ? args[1] : "text-spike.png");

        if (!File.Exists(fontPath))
        {
            Console.Error.WriteLine($"字体不存在：{fontPath}");
            return 2;
        }

        Console.WriteLine($"字体：{fontPath}（{new FileInfo(fontPath).Length:N0} 字节）");

        int status = 0;
        status |= InspectWithEngineParser(fontPath);
        status |= RenderWithSkia(fontPath, outputPath);
        return status;
    }

    private static string FindDefaultFont()
    {
        // 仓库里 OME 自带的 Noto Sans JP（OFL），与 Godot 外壳用的同一份：从输出目录往上找仓库.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "upstream", "godot", "assets", "NotoSansJP-Regular.otf");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("找不到 upstream/godot/assets/NotoSansJP-Regular.otf，请把字体路径作为第一个参数传入。");
    }

    /// <summary>引擎自己的解析器看这份字体：有家族名、有字重、每个字符都有字形吗。</summary>
    private static int InspectWithEngineParser(string fontPath)
    {
        Console.WriteLine();
        Console.WriteLine("== 引擎 OpenTypeFace（原样链接的 upstream 源码）==");
        IReadOnlyList<OpenTypeFace> faces;
        try
        {
            faces = OpenTypeFace.ReadFile(fontPath);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException)
        {
            Console.Error.WriteLine($"OpenTypeFace 读不了这份字体：{error.Message}");
            return 1;
        }

        Console.WriteLine($"字体面数：{faces.Count}");
        foreach (OpenTypeFace face in faces)
        {
            string? family = face.Name(1) ?? face.Name(16) ?? face.Name(4);
            Console.WriteLine(
                $"  #{face.Index} family={family ?? "<无>"} weight={face.WeightClass} glyphs={face.GlyphCount} "
                + $"upem={face.UnitsPerEm} asc={face.HorizontalAscender} desc={face.HorizontalDescender} "
                + $"cff={face.HasCffOutlines} variable={face.IsVariable}");
        }

        OpenTypeFace primary = faces[0];
        int checkedCount = 0;
        var missingList = new List<string>();
        var inklessList = new List<string>();
        foreach (Rune rune in Sample.EnumerateRunes())
        {
            if (rune.Value is '\n' or ' ' or 0x3000) continue;
            checkedCount++;
            int glyph = primary.GlyphIndex(rune.Value);
            if (glyph == 0)
            {
                missingList.Add($"U+{rune.Value:X4}");
                continue;
            }
            if (!primary.HasInk(glyph, 1)) inklessList.Add($"U+{rune.Value:X4}");
        }

        Console.WriteLine($"覆盖：{checkedCount - missingList.Count}/{checkedCount} 个字符有字形，"
                          + $"缺失 {missingList.Count} 个"
                          + (missingList.Count > 0 ? $"（{string.Join(" ", missingList)}）" : "（全中）"));
        Console.WriteLine($"有字形但无墨迹（空盒子）：{inklessList.Count} 个"
                          + (inklessList.Count > 0 ? $"（{string.Join(" ", inklessList)}）" : ""));
        return missingList.Count == 0 ? 0 : 1;
    }

    /// <summary>在没有 GDI 的托管进程里把同一段文本画成 PNG：灰阶抗锯齿，逐行 baseline 对齐。</summary>
    private static int RenderWithSkia(string fontPath, string outputPath)
    {
        Console.WriteLine();
        Console.WriteLine("== SkiaSharp 栅格化（托管进程，无 GDI）==");
        using SKTypeface typeface = SKTypeface.FromFile(fontPath)
            ?? throw new InvalidOperationException($"Skia 打不开字体：{fontPath}");
        Console.WriteLine($"Skia 读到的字形数：{typeface.GlyphCount}，家族名：{typeface.FamilyName}");

        const int width = 960;
        const int height = 420;
        const float fontSize = 34;
        using var paint = new SKPaint { IsAntialias = true, Color = SKColors.Black };
        // SkiaSharp 4 起，字号与字形边缘从 SKPaint 移到 SKFont.
        using var font = new SKFont(typeface, fontSize)
        {
            Edging = SKFontEdging.Antialias,
            Subpixel = false,
            Hinting = SKFontHinting.Normal,
        };
        using var surface = SKSurface.Create(
            new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        SKCanvas canvas = surface.Canvas;
        canvas.Clear(SKColors.White);

        float y = 20 + fontSize;
        const float lineHeight = fontSize * 1.45f;
        string[] lines = Sample.Split('\n');
        for (int index = 0; index < lines.Length; index++)
            canvas.DrawText($"{index + 1}: {lines[index]}", 24, y + index * lineHeight, font, paint);

        // 同一字体两个字号量同一串字：宽度应随字号线性，说明是重新栅格化而不是位图拉伸.
        using var smallPaint = new SKPaint { IsAntialias = true, Color = SKColors.DimGray };
        using var smallFont = new SKFont(typeface, 18) { Edging = SKFontEdging.Antialias, Subpixel = false };
        float advanceSmall = smallFont.MeasureText("魔導巧殻");
        float advanceLarge = font.MeasureText("魔導巧殻");
        Console.WriteLine($"「魔導巧殻」宽度：18px={advanceSmall:0.0} 34px={advanceLarge:0.0} "
                          + $"(比例 {(advanceLarge / advanceSmall):0.000}，期望 {fontSize / 18:0.000})");
        canvas.DrawText($"18px width={advanceSmall:0.0}  34px width={advanceLarge:0.0}", 24, height - 24,
                        smallFont, smallPaint);

        using SKImage image = surface.Snapshot();
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        using (FileStream stream = File.Create(outputPath))
            data.SaveTo(stream);

        Console.WriteLine($"位图已保存：{outputPath}（{width}×{height}, {new FileInfo(outputPath).Length:N0} 字节）");
        return 0;
    }
}
