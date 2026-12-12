using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Maison.Services.Chat;

/// <summary>
/// Counts local chat replies and estimates the data-centre cooling water a cloud AI would have used for them.
/// Stored as <c>{"replies": n}</c> in the given file.
/// </summary>
public sealed class WaterMeter(string file)
{
    public const double MlPerReply = 2.0;
    public const double GlassMl = 250.0;

    public const string NudgeText = "💧 That's a glass of water a data centre didn't drink. Maybe go have one yourself!";
    public const string InfoText = "An estimate of the cooling water a cloud AI's data centre would have used for these replies: published figures range from 0.26 mL (Google, 2025) to 2.2 mL (UC Riverside, 2023) per reply; maison counts 2 mL. Electricity uses water too, so this is water a data centre didn't use, not a net saving.";

    private sealed record Data(long Replies);

    private long _replies = Read(file);

    public long Replies => _replies;
    public double Millilitres => Replies * MlPerReply;

    /// <summary>Adds one reply and saves; true when this reply pushed the total across a new 250 mL multiple.</summary>
    public bool AddReply()
    {
        var before = Math.Floor(Millilitres / GlassMl);
        _replies++;
        Save();
        return Math.Floor(Millilitres / GlassMl) > before;
    }

    public string TotalText()
    {
        var ml = Millilitres;
        return ml >= 1000
            ? $"💧 {(ml / 1000).ToString("0.0", CultureInfo.InvariantCulture)} L of data-centre water not used"
            : $"💧 {ml.ToString("0", CultureInfo.InvariantCulture)} mL of data-centre water not used";
    }

    private static long Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return 0;
            var d = JsonSerializer.Deserialize<Data>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return Math.Max(0, d?.Replies ?? 0);
        }
        catch { return 0; }
    }

    private void Save()
    {
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new Data(_replies), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        File.Move(tmp, file, true);
    }
}
