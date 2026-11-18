using System.Text.Json;
using HourReport.Api.Models;
using Microsoft.Extensions.Options;

namespace HourReport.Api.Services;

/// <summary>Chưa cài đặt người gửi (tên nhân viên) nên không lưu/gửi được báo cáo.</summary>
public sealed class NotConfiguredException()
    : InvalidOperationException("Chưa cài đặt người gửi. Mở Cài đặt mail, nhập tên nhân viên và lưu trước khi nhập báo cáo.");

/// <summary>
/// Lưu báo cáo theo từng người gửi, mỗi ngày 1 file JSON: Data/reports/{Tên nhân viên}/yyyyMMdd.json.
/// Chưa cài đặt người gửi thì chỉ xem được bảng trống, không ghi file.
/// Dữ liệu nhỏ → không cần database.
/// </summary>
public sealed class ReportStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly HourReportOptions _opt;
    private readonly SettingsStore _settings;
    private readonly ILogger<ReportStore> _logger;
    private readonly string _folder;

    public ReportStore(IOptions<HourReportOptions> options, IWebHostEnvironment env, SettingsStore settings,
        ILogger<ReportStore> logger)
    {
        _opt = options.Value;
        _settings = settings;
        _logger = logger;
        var root = Path.IsPathRooted(_opt.DataFolder)
            ? _opt.DataFolder
            : Path.Combine(env.ContentRootPath, _opt.DataFolder);
        _folder = Path.Combine(root, "reports");
        Directory.CreateDirectory(_folder);
    }

    public async Task<DailyReport> GetAsync(DateOnly date, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try { return await ReadUnlockedAsync(date, ct); }
        finally { _lock.Release(); }
    }

    /// <summary>Đọc - sửa - ghi trong cùng 1 lock (tránh đè dữ liệu khi lưu và gửi cùng lúc).</summary>
    public async Task<DailyReport> UpdateAsync(DateOnly date, Action<DailyReport> mutate, CancellationToken ct = default)
    {
        var folder = UserFolder() ?? throw new NotConfiguredException();
        await _lock.WaitAsync(ct);
        try
        {
            var report = await ReadUnlockedAsync(date, ct);
            mutate(report);
            Normalize(report);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, FileOf(date));
            var tmp = path + ".tmp";
            await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(report, JsonOpts), ct);
            File.Move(tmp, path, overwrite: true);
            return report;
        }
        finally { _lock.Release(); }
    }

    private async Task<DailyReport> ReadUnlockedAsync(DateOnly date, CancellationToken ct)
    {
        var folder = UserFolder();
        var path = folder == null ? null : Path.Combine(folder, FileOf(date));
        DailyReport report;
        if (path != null && File.Exists(path))
        {
            await using var fs = File.OpenRead(path);
            report = await JsonSerializer.DeserializeAsync<DailyReport>(fs, JsonOpts, ct) ?? new DailyReport();
        }
        else
        {
            report = new DailyReport();
        }
        report.Date = date.ToString("yyyy-MM-dd");
        Normalize(report);
        return report;
    }

    /// <summary>Đảm bảo luôn đủ 8 dòng theo đúng thứ tự Slots trong cấu hình.</summary>
    private void Normalize(DailyReport report)
    {
        var byTime = report.Rows
            .Where(r => !string.IsNullOrWhiteSpace(r.ReportTime))
            .GroupBy(r => r.ReportTime)
            .ToDictionary(g => g.Key, g => g.Last());

        report.Rows = _opt.Slots.Select(s =>
        {
            var row = byTime.TryGetValue(s.ReportTime, out var r) ? r : new ReportRow();
            row.ReportTime = s.ReportTime;
            if (string.IsNullOrWhiteSpace(row.StartingTime)) row.StartingTime = s.StartingTime;
            row.Completed = string.Equals(row.Completed?.Trim(), "Y", StringComparison.OrdinalIgnoreCase) ? "Y" : "N";
            row.JobContent ??= "";
            row.CompletingTime ??= "";
            row.Remark ??= "";
            return row;
        }).ToList();
    }

    private static string FileOf(DateOnly date) => $"{date:yyyyMMdd}.json";

    /// <summary>Thư mục báo cáo của người dùng hiện tại (Data/reports/{Tên nhân viên}); null nếu chưa chọn/cài đặt.</summary>
    private string? UserFolder()
    {
        var name = SettingsStore.SafeFolderName(_settings.Employee);
        return name == null ? null : Path.Combine(_folder, name);
    }
}
