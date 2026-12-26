// Makes a folder of invented photos, sounds and documents with duplicates, for trying the app and for screenshots.
// Usage: dotnet run --project tools/MakeSamples -- C:\Some\Empty\Folder
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;

if (args.Length != 1) { Console.Error.WriteLine("Give one folder that does not exist yet."); return 1; }
string root = Path.GetFullPath(args[0]);
if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any()) { Console.Error.WriteLine("That folder is not empty. Nothing was written."); return 1; }

var day = new DateTime(2019, 6, 1, 10, 0, 0, DateTimeKind.Utc);
int n = 0;
void Put(string content, byte[] bytes, params string[] places)
{
    for (int i = 0; i < places.Length; i++)
    {
        string path = Path.Combine(root, places[i]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, day.AddDays(n * 9 + i));
    }
    n++;
}

// Landscapes: the same scene in several folders.
(string Name, string Sky, string Low, string Land, bool Sun)[] scenes =
[
    ("Lake at sunset", "#2b3a67", "#f4a261", "#1d3b3a", true), ("Morning hills", "#8ecae6", "#fefae0", "#588157", true),
    ("Desert walk", "#f6bd60", "#f7ede2", "#bc6c25", true), ("Night by the sea", "#0b132b", "#3a506b", "#1c2541", false),
    ("Forest path", "#cad2c5", "#84a98c", "#354f52", false), ("Snowy ridge", "#a2d2ff", "#ffffff", "#8d99ae", true),
    ("Red canyon", "#ffb4a2", "#ffcdb2", "#9d0208", false), ("Spring meadow", "#90e0ef", "#caf0f8", "#70e000", true),
];
for (int i = 0; i < scenes.Length; i++)
{
    var s = scenes[i];
    byte[] jpg = Landscape(s.Sky, s.Low, s.Land, s.Sun, i);
    string file = s.Name + ".jpg";
    var places = new List<string> { $@"Pictures\Holiday 2019\{file}", $@"Phone backup\To sort\IMG_{4100 + i}.jpg" };
    if (i % 2 == 0) places.Add($@"Pictures\New folder\{file}");
    if (i % 4 == 0) places.Add($@"Pictures\Holiday 2019\{s.Name} (1).jpg");
    Put(s.Name, jpg, [.. places]);
}
Put("only", Landscape("#ffafcc", "#bde0fe", "#6d597a", true, 99), @"Pictures\Holiday 2019\Only copy.jpg");
Put("only", Landscape("#fde4cf", "#fbf8cc", "#0081a7", false, 98), @"Phone backup\To sort\IMG_4999.jpg");

Put("sound", Tune([392, 440, 494, 587, 494, 440]), @"Music\Doorbell idea.wav", @"Phone backup\To sort\Recording 3.wav");
Put("sound", Tune([262, 330, 392, 523]), @"Music\Four notes.wav", @"Pictures\New folder\Four notes.wav");
Put("text", Encoding.UTF8.GetBytes("Packing list\r\n\r\n- Tent\r\n- Sun cream\r\n- Camera charger\r\n"), @"Documents\Packing list.txt", @"Documents\Old\Packing list.txt", @"Phone backup\To sort\Packing list.txt");
Put("pdf", Pdf("Sample garden plan"), @"Documents\Garden plan.pdf", @"Documents\Old\Garden plan.pdf");
Put("text", Encoding.UTF8.GetBytes("This note has no copy anywhere.\r\n"), @"Documents\Old\Note.txt");
Console.WriteLine($"Made {Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Count()} sample files in {root}");
return 0;

static byte[] Landscape(string sky, string low, string land, bool sun, int seed)
{
    const int w = 1600, h = 1200;
    var random = new Random(seed);
    using var b = new Bitmap(w, h);
    using (var g = Graphics.FromImage(b))
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var back = new LinearGradientBrush(new Rectangle(0, 0, w, h), ColorTranslator.FromHtml(sky), ColorTranslator.FromHtml(low), 90)) g.FillRectangle(back, 0, 0, w, h);
        int x = random.Next(300, 1300), y = random.Next(200, 420);
        using (var light = new SolidBrush(sun ? Color.FromArgb(235, 255, 240, 190) : Color.FromArgb(220, 235, 240, 250))) g.FillEllipse(light, x, y, sun ? 210 : 120, sun ? 210 : 120);
        var c = ColorTranslator.FromHtml(land);
        for (int layer = 0; layer < 4; layer++)
        {
            double phase = random.NextDouble() * 6, top = 600 + layer * 130;
            var line = new List<PointF> { new(0, h) };
            for (int px = 0; px <= w; px += 20) line.Add(new(px, (float)(top + Math.Sin(px / (260.0 - layer * 30) + phase) * (90 - layer * 14) + Math.Sin(px / 90.0 + phase * 2) * 22)));
            line.Add(new(w, h));
            double f = 1.35 - layer * .28;
            using var brush = new SolidBrush(Color.FromArgb(255, Math.Min(255, (int)(c.R * f)), Math.Min(255, (int)(c.G * f)), Math.Min(255, (int)(c.B * f))));
            g.FillPolygon(brush, line.ToArray());
        }
    }
    using var m = new MemoryStream();
    b.Save(m, ImageFormat.Jpeg);
    return m.ToArray();
}

static byte[] Tune(int[] notes)
{
    const int rate = 22050;
    int each = rate * 3 / 5;
    using var m = new MemoryStream();
    using var w = new BinaryWriter(m);
    int bytes = notes.Length * each * 2;
    w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
    w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(bytes);
    foreach (int note in notes)
        for (int i = 0; i < each; i++) w.Write((short)(Math.Sin(2 * Math.PI * note * i / rate) * 9000 * Math.Exp(-3.0 * i / each)));
    return m.ToArray();
}

static byte[] Pdf(string title)
{
    string text = $"BT /F1 34 Tf 72 700 Td ({title}) Tj ET 0.4 0.6 0.4 rg 72 420 200 200 re f 0.8 0.7 0.4 rg 300 420 200 200 re f";
    string[] objects = ["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>", $"<</Length {text.Length}>>stream\n{text}\nendstream", "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>"];
    var s = new StringBuilder("%PDF-1.4\n");
    var at = new List<int>();
    for (int i = 0; i < objects.Length; i++) { at.Add(s.Length); s.Append($"{i + 1} 0 obj{objects[i]}endobj\n"); }
    int table = s.Length;
    s.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
    foreach (int a in at) s.Append($"{a:D10} 00000 n \n");
    s.Append($"trailer<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{table}\n%%EOF");
    return Encoding.ASCII.GetBytes(s.ToString());
}
