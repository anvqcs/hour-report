using System.Text.Json;
using HourReport.Api.Models;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using MimeKit;

namespace HourReport.Api.Services;

/// <summary>
/// Cài đặt mail riêng cho từng người dùng (người gửi), lưu ở Data/settings/{Tên nhân viên}.json.
/// Người dùng hiện tại lấy từ cookie "hour-user" do server đặt khi lưu cài đặt (mỗi trình duyệt 1 người).
/// Mất/xóa cookie → trình duyệt đó phải cài đặt lại. Giá trị mặc định cho người mới lấy từ appsettings.json.
/// Mật khẩu mã hóa bằng Data Protection, không bao giờ trả về giao diện.
/// </summary>
public sealed class SettingsStore
{
    public const string CookieName = "hour-user";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly string[] SecurityValues = Enum.GetNames<SecureSocketOptions>();

    private readonly HourReportOptions _opt;
    private readonly IDataProtector _protector;
    private readonly IHttpContextAccessor _http;
    private readonly ILogger<SettingsStore> _logger;
    private readonly string _root;
    private readonly string _folder;
    private readonly object _lock = new();
    private readonly Dictionary<string, UserSettings> _users = new(StringComparer.OrdinalIgnoreCase);

    public SettingsStore(IOptions<HourReportOptions> options, IDataProtectionProvider dp, IHttpContextAccessor http,
        IWebHostEnvironment env, ILogger<SettingsStore> logger)
    {
        _opt = options.Value;
        _protector = dp.CreateProtector("HourReport.MailPassword.v1");
        _http = http;
        _logger = logger;
        _root = Path.IsPathRooted(_opt.DataFolder) ? _opt.DataFolder : Path.Combine(env.ContentRootPath, _opt.DataFolder);
        _folder = Path.Combine(_root, "settings");
        Directory.CreateDirectory(_folder);
        MigrateLegacy();
        foreach (var file in Directory.GetFiles(_folder, "*.json"))
        {
            var s = Load(file);
            if (s != null && SafeFolderName(s.Employee) is { } name) _users[name] = s;
        }
    }

    /// <summary>Danh sách người dùng đã cài đặt.</summary>
    public List<string> Users()
    {
        lock (_lock) return _users.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public bool Exists(string? name)
    {
        lock (_lock) return name != null && _users.ContainsKey(name.Trim());
    }

    /// <summary>Tên người dùng hiện tại (đã cài đặt); null nếu request không chọn hoặc chọn người chưa có.</summary>
    public string? CurrentUser
    {
        get
        {
            var ctx = _http.HttpContext;
            if (ctx == null) return null;
            var raw = ctx.Request.Cookies[CookieName];
            if (string.IsNullOrWhiteSpace(raw)) return null;
            // ASP.NET tự mã hóa/giải mã giá trị cookie.
            var name = raw.Trim();
            lock (_lock) return _users.TryGetValue(name, out var s) ? s.Employee : null;
        }
    }

    private UserSettings Current()
    {
        var name = CurrentUser;
        lock (_lock) return name != null && _users.TryGetValue(name, out var s) ? s : new UserSettings();
    }

    /// <summary>Tên nhân viên của người dùng hiện tại ("" nếu chưa chọn/chưa cài đặt).</summary>
    public string Employee => CurrentUser ?? "";

    /// <summary>Nhóm của người dùng hiện tại (vd DevHCM, BAHCM); chưa đặt → mặc định HourReport:Team.</summary>
    public string Team => Pick(Current().Team, _opt.Team);

    /// <summary>Cấu hình mail của người dùng hiện tại, đã giải mã mật khẩu.</summary>
    public MailOptions Mail
    {
        get
        {
            var s = Current();
            return Merge(s, Unprotect(s.PasswordProtected));
        }
    }

    /// <summary>Cài đặt của người dùng hiện tại; chưa chọn → form trống với giá trị mặc định.</summary>
    public SettingsView View()
    {
        var s = Current();
        var m = Merge(s, null);
        return new SettingsView
        {
            Employee = s.Employee,
            Team = Pick(s.Team, _opt.Team),
            FromName = m.FromName,
            Host = m.Host,
            Port = m.Port,
            Security = m.Security,
            User = m.User,
            HasPassword = !string.IsNullOrEmpty(s.PasswordProtected),
            Password = Unprotect(s.PasswordProtected) ?? "",
            To = m.To,
            Cc = m.Cc,
            SaveToSent = m.SaveToSent,
            CcSelf = m.CcSelf,
            ImapPort = m.ImapPort,
            SentFolder = m.SentFolder,
        };
    }

    /// <summary>Kiểm tra dữ liệu nhập; trả danh sách lỗi (rỗng = hợp lệ).</summary>
    public static List<string> Validate(SaveSettingsRequest req)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(req.Employee)) errors.Add("Chưa nhập tên nhân viên.");
        else if (SafeFolderName(req.Employee) != req.Employee.Trim())
            errors.Add("Tên nhân viên có ký tự không dùng được trong tên file/thư mục (\\ / : * ? \" < > |).");
        if (!string.IsNullOrWhiteSpace(req.Team) && SafeFolderName(req.Team) != req.Team.Trim())
            errors.Add("Nhóm có ký tự không dùng được trong tên file (\\ / : * ? \" < > |).");
        if (string.IsNullOrWhiteSpace(req.Host)) errors.Add("Chưa nhập máy chủ SMTP.");
        if (req.Port is < 1 or > 65535) errors.Add("Cổng SMTP phải từ 1 đến 65535.");
        if (!SecurityValues.Contains(req.Security, StringComparer.OrdinalIgnoreCase))
            errors.Add($"Kiểu bảo mật không hợp lệ: {req.Security}.");
        if (!string.IsNullOrWhiteSpace(req.User) && !IsEmail(req.User))
            errors.Add($"Email đăng nhập không hợp lệ: {req.User}.");
        if (req.SaveToSent && req.ImapPort is < 1 or > 65535) errors.Add("Cổng IMAP phải từ 1 đến 65535.");
        if (Clean(req.To).Count == 0) errors.Add("Cần ít nhất 1 email người nhận.");
        foreach (var e in Clean(req.To).Concat(Clean(req.Cc)).Where(e => !IsEmail(e)))
            errors.Add($"Email không hợp lệ: {e}.");
        return errors;
    }

    /// <summary>
    /// Lưu cài đặt cho người dùng hiện tại (theo cookie), hoặc tạo người mới nếu trình duyệt chưa có cookie.
    /// Nhập tên đã có cài đặt (xóa cookie, đổi máy, hoặc đổi sang tên người khác) → ghi đè file cài đặt của tên đó
    /// và trình duyệt chuyển sang người đó; báo cáo của tên đó giữ nguyên. Mật khẩu để trống = giữ mật khẩu đã lưu.
    /// Đổi sang tên chưa có → đổi tên file cài đặt và thư mục báo cáo theo.
    /// </summary>
    public (SettingsView? View, string? Error) Save(SaveSettingsRequest req)
    {
        var current = CurrentUser;
        var cookieUser = current; // người dùng của trình duyệt đang lưu (theo cookie)
        var name = req.Employee.Trim();
        lock (_lock)
        {
            if (_users.TryGetValue(name, out var existing))
                current = existing.Employee; // tên đã có cài đặt → ghi đè cài đặt của tên đó (không đổi tên/di chuyển gì)

            // Mật khẩu để trống chỉ được "giữ mật khẩu cũ" khi chính trình duyệt của người đó lưu (cookie trùng).
            // Trình duyệt khác ghi đè bằng tên người khác thì không thừa hưởng mật khẩu đã lưu, vì mật khẩu
            // giờ được hiển thị lại trên form → tránh lấy mật khẩu của người khác chỉ bằng cách gõ tên.
            var ownBrowser = cookieUser != null && cookieUser.Equals(current, StringComparison.OrdinalIgnoreCase);

            _users.TryGetValue(current ?? "", out var old);
            var next = new UserSettings
            {
                Employee = name,
                Team = req.Team?.Trim() ?? "",
                FromName = req.FromName.Trim(),
                Host = req.Host.Trim(),
                Port = req.Port,
                Security = SecurityValues.First(v => v.Equals(req.Security, StringComparison.OrdinalIgnoreCase)),
                User = req.User.Trim(),
                PasswordProtected = req.ClearPassword ? null
                    : !string.IsNullOrEmpty(req.Password) ? _protector.Protect(req.Password)
                    : ownBrowser ? old?.PasswordProtected : null,
                To = Clean(req.To),
                Cc = Clean(req.Cc),
                SaveToSent = req.SaveToSent,
                CcSelf = NormalizeCcSelf(req.CcSelf),
                ImapPort = req.ImapPort,
                SentFolder = req.SentFolder?.Trim() ?? "",
            };
            Write(next);

            if (current != null && !current.Equals(name, StringComparison.Ordinal))
            {
                // Đổi tên (kể cả chỉ đổi hoa/thường): bỏ file cũ, chuyển thư mục báo cáo sang tên mới.
                _users.Remove(current);
                var oldFile = FileOf(current);
                // Chỉ khác hoa/thường trên Windows là cùng 1 file (vừa ghi) → không xóa.
                if (File.Exists(oldFile) && (!current.Equals(name, StringComparison.OrdinalIgnoreCase) || !OperatingSystem.IsWindows()))
                    File.Delete(oldFile);
                MoveReports(current, name);
            }
            _users[name] = next;
        }
        return (ViewOf(name), null);
    }

    private SettingsView ViewOf(string name)
    {
        // View() đọc người dùng từ request; sau khi đổi tên/tạo mới thì request vẫn mang tên cũ → dựng trực tiếp.
        UserSettings s;
        lock (_lock) s = _users[name];
        var m = Merge(s, null);
        return new SettingsView
        {
            Employee = s.Employee, Team = Pick(s.Team, _opt.Team), FromName = m.FromName, Host = m.Host, Port = m.Port, Security = m.Security,
            User = m.User, HasPassword = !string.IsNullOrEmpty(s.PasswordProtected),
            Password = Unprotect(s.PasswordProtected) ?? "", To = m.To, Cc = m.Cc,
            SaveToSent = m.SaveToSent, CcSelf = m.CcSelf, ImapPort = m.ImapPort, SentFolder = m.SentFolder,
        };
    }

    /// <summary>Xóa cài đặt của người dùng hiện tại (giữ lại báo cáo trong Data/reports).</summary>
    public bool DeleteCurrent()
    {
        var current = CurrentUser;
        if (current == null) return false;
        lock (_lock)
        {
            _users.Remove(current);
            if (File.Exists(FileOf(current))) File.Delete(FileOf(current));
        }
        return true;
    }

    private string FileOf(string name) => Path.Combine(_folder, $"{name}.json");

    private void Write(UserSettings s)
    {
        var path = FileOf(s.Employee);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, JsonOpts));
        File.Move(tmp, path, overwrite: true);
    }

    private void MoveReports(string from, string to)
    {
        var src = Path.Combine(_root, "reports", from);
        var dst = Path.Combine(_root, "reports", to);
        if (!Directory.Exists(src)) return;
        try
        {
            if (from.Equals(to, StringComparison.OrdinalIgnoreCase))
            {
                // Chỉ đổi hoa/thường: Windows không cho Move trực tiếp → qua tên tạm.
                var tmp = src + ".rename";
                Directory.Move(src, tmp);
                Directory.Move(tmp, dst);
            }
            else if (!Directory.Exists(dst)) Directory.Move(src, dst);
            else _logger.LogWarning("Thư mục báo cáo {Dst} đã có, giữ nguyên báo cáo cũ ở {Src}.", dst, src);
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Không chuyển được thư mục báo cáo {Src} → {Dst}.", src, dst); }
    }

    /// <summary>
    /// Bản cũ chỉ có 1 người dùng: Data/settings.json + báo cáo trong Data/reports/*.json (hoặc Data/reports/{tên}).
    /// Chuyển sang Data/settings/{tên}.json và Data/reports/{tên}/.
    /// </summary>
    private void MigrateLegacy()
    {
        var legacy = Path.Combine(_root, "settings.json");
        if (!File.Exists(legacy)) return;
        var s = Load(legacy);
        var name = SafeFolderName(s?.Employee);
        if (s == null || name == null) return;
        s.Employee = name;
        if (!File.Exists(FileOf(name))) Write(s);
        File.Move(legacy, legacy + ".migrated", overwrite: true);

        var reports = Path.Combine(_root, "reports");
        if (!Directory.Exists(reports)) return;
        var target = Path.Combine(reports, name);
        Directory.CreateDirectory(target);
        foreach (var old in Directory.GetFiles(reports, "*.json"))
        {
            var dst = Path.Combine(target, Path.GetFileName(old));
            if (!File.Exists(dst)) File.Move(old, dst);
        }
        _logger.LogInformation("Đã chuyển cài đặt + báo cáo cũ sang người dùng {Name}.", name);
    }

    /// <summary>Cấu hình mail dựng từ form (chưa lưu) để thử kết nối. Mật khẩu trống = dùng mật khẩu đã lưu.</summary>
    public MailOptions FromRequest(SaveSettingsRequest req)
    {
        var current = Mail;
        return new MailOptions
        {
            Host = req.Host.Trim(),
            Port = req.Port,
            Security = req.Security,
            User = req.User.Trim(),
            Password = !string.IsNullOrEmpty(req.Password) ? req.Password : current.Password,
            FromName = req.FromName.Trim(),
            FromAddress = req.User.Trim(),
            To = Clean(req.To),
            Cc = Clean(req.Cc),
            SaveToSent = req.SaveToSent,
            CcSelf = NormalizeCcSelf(req.CcSelf),
            ImapPort = req.ImapPort,
            SentFolder = req.SentFolder?.Trim() ?? "",
            SubjectTemplate = current.SubjectTemplate,
            PickupFolder = current.PickupFolder,
        };
    }

    private MailOptions Merge(UserSettings s, string? password)
    {
        var d = _opt.Mail;
        var user = Pick(s.User, d.User);
        return new MailOptions
        {
            Host = Pick(s.Host, d.Host),
            Port = string.IsNullOrWhiteSpace(s.Host) ? d.Port : s.Port,
            Security = string.IsNullOrWhiteSpace(s.Host) ? d.Security : s.Security,
            User = user,
            Password = password ?? d.Password,
            FromName = Pick(s.FromName, d.FromName),
            // Người gửi = email đăng nhập, trừ khi appsettings chỉ định riêng.
            FromAddress = Pick(d.FromAddress, user),
            To = s.To.Count > 0 ? s.To.ToList() : d.To.ToList(),
            Cc = s.To.Count > 0 ? s.Cc.ToList() : d.Cc.ToList(),
            SubjectTemplate = d.SubjectTemplate,
            PickupFolder = d.PickupFolder,
            // Cài đặt trên giao diện (đã lưu) thắng appsettings.
            SaveToSent = string.IsNullOrWhiteSpace(s.Host) ? d.SaveToSent : s.SaveToSent,
            CcSelf = NormalizeCcSelf(string.IsNullOrWhiteSpace(s.Host) ? d.CcSelf : s.CcSelf),
            ImapPort = string.IsNullOrWhiteSpace(s.Host) ? d.ImapPort : s.ImapPort,
            SentFolder = string.IsNullOrWhiteSpace(s.Host) ? d.SentFolder : s.SentFolder,
        };
    }

    private UserSettings? Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path), JsonOpts);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Không đọc được {Path}.", path);
            return null;
        }
    }

    private string? Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        try { return _protector.Unprotect(value); }
        catch (Exception ex)
        {
            // Khóa mã hóa bị mất/đổi máy → phải nhập lại mật khẩu.
            _logger.LogWarning(ex, "Không giải mã được mật khẩu mail, hãy nhập lại trong Cài đặt.");
            return null;
        }
    }

    // Ký tự cấm trong tên file/thư mục của Windows; dùng chung cho cả Linux (Docker) để dữ liệu chuyển qua lại được.
    private static readonly char[] BadNameChars = "\\/:*?\"<>|".ToCharArray();

    /// <summary>Tên nhân viên dùng làm tên thư mục; null nếu trống hoặc không hợp lệ (ký tự cấm, ".", "..").</summary>
    public static string? SafeFolderName(string? employee)
    {
        var name = (employee ?? "").Trim().TrimEnd('.');
        if (name.Length == 0 || name.IndexOfAny(BadNameChars) >= 0 || name.Any(char.IsControl)) return null;
        return name;
    }

    /// <summary>CC về chính mình: none | all | last (giá trị lạ → none).</summary>
    public static string NormalizeCcSelf(string? v) =>
        (v ?? "").Trim().ToLowerInvariant() is "all" or "last" ? v!.Trim().ToLowerInvariant() : "none";

    private static string Pick(string? a, string? b) => !string.IsNullOrWhiteSpace(a) ? a.Trim() : (b ?? "").Trim();

    private static List<string> Clean(IEnumerable<string>? list) =>
        (list ?? Enumerable.Empty<string>())
            .Select(x => x?.Trim() ?? "")
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static bool IsEmail(string s) =>
        MailboxAddress.TryParse(s, out var m) && m.Address.Contains('@') && !m.Address.EndsWith('@');
}
