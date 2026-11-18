using System.Text;
using HourReport.Api.Models;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace HourReport.Api.Services;

/// <summary>Kết quả gửi: gửi SMTP thành công; bản sao trong thư mục đã gửi có thể lưu được hoặc không.</summary>
public sealed record SendOutcome(string? SentFolder, string? SentCopyError);

public sealed class MailService
{
    // Tên thư mục đã gửi hay gặp (GroupWare Hanbiro, Outlook, Gmail, bản tiếng Hàn/Việt).
    private static readonly string[] SentNames =
    {
        "Sent", "SentMail", "Sent Mail", "Sent Messages", "Sent Items", "INBOX.Sent", "[Gmail]/Sent Mail",
        "보낸편지함", "보낸 편지함", "Thư đã gửi",
    };

    private readonly HourReportOptions _opt;
    private readonly SettingsStore _settings;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<MailService> _logger;

    public MailService(IOptions<HourReportOptions> options, SettingsStore settings, IWebHostEnvironment env,
        ILogger<MailService> logger)
    {
        _opt = options.Value;
        _settings = settings;
        _env = env;
        _logger = logger;
    }

    public string BuildSubject(DateOnly date, string reportTime) =>
        _settings.Mail.SubjectTemplate
            .Replace("{Team}", _settings.Team)
            .Replace("{Employee}", _settings.Employee)
            .Replace("{Date}", date.ToString("yyyyMMdd"))
            .Replace("{Hour}", reportTime);

    /// <summary>
    /// Gửi mail qua SMTP; lỗi SMTP → ném exception. Sau đó lưu bản sao vào thư mục đã gửi qua IMAP;
    /// lỗi ở bước này không làm hỏng lần gửi, chỉ trả về trong <see cref="SendOutcome.SentCopyError"/>.
    /// </summary>
    public async Task<SendOutcome> SendReportAsync(DateOnly date, string reportTime, string fileName, byte[] attachment,
        CancellationToken ct)
    {
        var m = _settings.Mail; // đọc 1 lần, tránh cài đặt đổi giữa chừng
        if (m.To.Count == 0) throw new InvalidOperationException("Chưa cấu hình người nhận. Mở Cài đặt mail để nhập.");
        if (string.IsNullOrWhiteSpace(m.FromAddress))
            throw new InvalidOperationException("Chưa cấu hình email gửi. Mở Cài đặt mail để nhập.");

        var msg = new MimeMessage();
        msg.From.Add(new MailboxAddress(m.FromName, m.FromAddress));
        foreach (var to in m.To) msg.To.Add(MailboxAddress.Parse(to));
        // CC về chính mình chỉ theo lựa chọn "CC về chính mình" (none/last/all). Email của mình lỡ nhập
        // trong ô CC bị bỏ qua, nếu không chọn "1 báo cáo cuối ngày" vẫn sẽ CC cả 8 báo cáo.
        foreach (var cc in m.Cc.Where(c => !c.Equals(m.FromAddress, StringComparison.OrdinalIgnoreCase)))
            msg.Cc.Add(MailboxAddress.Parse(cc));
        if (CcSelfFor(m, reportTime) && !m.To.Contains(m.FromAddress, StringComparer.OrdinalIgnoreCase))
            msg.Cc.Add(new MailboxAddress(m.FromName, m.FromAddress));
        msg.Subject = BuildSubject(date, reportTime);
        msg.Date = DateTimeOffset.Now;
        msg.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId(m.FromAddress.Split('@').Last());

        // Nội dung mail = tên file đính kèm (không có đuôi .xlsx), vd Hour_Report_DevHCM_VoQuocAn_20261030_17H.
        var body = new BodyBuilder { TextBody = Path.GetFileNameWithoutExtension(fileName) };
        body.Attachments.Add(fileName, attachment,
            new ContentType("application", "vnd.openxmlformats-officedocument.spreadsheetml.sheet"));
        msg.Body = body.ToMessageBody();

        // Chế độ test: ghi .eml ra thư mục, không gửi thật.
        if (!string.IsNullOrWhiteSpace(m.PickupFolder))
        {
            var folder = Path.IsPathRooted(m.PickupFolder) ? m.PickupFolder : Path.Combine(_env.ContentRootPath, m.PickupFolder);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(fileName)}_{DateTime.Now:HHmmss}.eml");
            await msg.WriteToAsync(path, ct);
            _logger.LogInformation("PickupFolder: đã ghi {Path}", path);
            return new SendOutcome(null, null);
        }

        if (string.IsNullOrWhiteSpace(m.Host))
            throw new InvalidOperationException("Chưa cấu hình máy chủ SMTP. Mở Cài đặt mail để nhập.");

        using (var smtp = await ConnectSmtpAsync(m, ct))
        {
            try
            {
                await smtp.SendAsync(msg, ct);
            }
            catch (SmtpCommandException ex) when (ex.ErrorCode == SmtpErrorCode.RecipientNotAccepted)
            {
                // Vd qmail: "5.1.1 sorry, no mailbox here by that name (chkuser)" = địa chỉ người nhận không tồn tại.
                throw new InvalidOperationException(
                    $"Máy chủ mail từ chối người nhận {ex.Mailbox?.Address}: địa chỉ không tồn tại hoặc không nhận thư " +
                    $"({(int)ex.StatusCode} {ex.Message.Trim()}). Kiểm tra lại ô Gửi tới / CC trong Cài đặt mail. Mail chưa được gửi.", ex);
            }
            catch (SmtpCommandException ex) when (ex.ErrorCode == SmtpErrorCode.SenderNotAccepted)
            {
                throw new InvalidOperationException(
                    $"Máy chủ mail từ chối địa chỉ gửi {ex.Mailbox?.Address} ({(int)ex.StatusCode} {ex.Message.Trim()}). " +
                    "Email đăng nhập phải đúng là hộp thư của bạn trên GroupWare.", ex);
            }
            await smtp.DisconnectAsync(true, ct);
        }
        _logger.LogInformation("Đã gửi mail {Subject} tới {To}", msg.Subject, string.Join(", ", m.To));

        if (!m.SaveToSent) return new SendOutcome(null, null);
        try
        {
            var folder = await SaveToSentAsync(msg, m, ct);
            _logger.LogInformation("Đã lưu bản sao vào thư mục {Folder}", folder);
            return new SendOutcome(folder, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Gửi được nhưng không lưu được vào thư mục đã gửi.");
            return new SendOutcome(null, ex.Message);
        }
    }

    /// <summary>
    /// Có CC về chính email gửi cho báo cáo giờ này không: "all" = mọi giờ,
    /// "last" = chỉ báo cáo cuối ngày (giờ cuối trong Slots, vd 17H — file cộng dồn đủ cả ngày).
    /// </summary>
    private bool CcSelfFor(MailOptions m, string reportTime) => m.CcSelf switch
    {
        "all" => true,
        "last" => _opt.Slots.Count > 0 && _opt.Slots[^1].ReportTime == reportTime,
        _ => false,
    };

    /// <summary>Kiểm tra cài đặt: đăng nhập SMTP, và IMAP + tìm thư mục đã gửi nếu bật lưu bản sao.</summary>
    public async Task<string> TestConnectionAsync(MailOptions m, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(m.Host)) throw new InvalidOperationException("Chưa nhập máy chủ SMTP.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        using (var smtp = await ConnectSmtpAsync(m, timeout.Token))
            await smtp.DisconnectAsync(true, timeout.Token);
        var result = $"Đăng nhập SMTP {m.Host}:{m.Port} thành công.";
        if (!m.SaveToSent) return result;

        using var imap = await ConnectImapAsync(m, timeout.Token);
        var sent = await FindSentFolderAsync(imap, m.SentFolder, timeout.Token);
        await imap.DisconnectAsync(true, timeout.Token);
        return $"{result} IMAP {m.Host}:{m.ImapPort} thành công, mail đã gửi sẽ lưu vào thư mục \"{sent.FullName}\".";
    }

    /// <summary>Lưu bản sao mail vào thư mục đã gửi (đánh dấu đã đọc), trả về tên thư mục.</summary>
    private async Task<string> SaveToSentAsync(MimeMessage msg, MailOptions m, CancellationToken ct)
    {
        using var imap = await ConnectImapAsync(m, ct);
        var folder = await FindSentFolderAsync(imap, m.SentFolder, ct);
        await folder.AppendAsync(msg, MessageFlags.Seen, ct);
        await imap.DisconnectAsync(true, ct);
        return folder.FullName;
    }

    private static async Task<IMailFolder> FindSentFolderAsync(ImapClient imap, string? preferred, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            try { return await imap.GetFolderAsync(preferred.Trim(), ct); }
            catch (FolderNotFoundException)
            {
                throw new InvalidOperationException($"Không có thư mục \"{preferred}\" trên máy chủ. Có: {await FolderListAsync(imap, ct)}.");
            }
        }

        // Máy chủ hỗ trợ SPECIAL-USE/XLIST thì hỏi thẳng thư mục Sent.
        if ((imap.Capabilities & (ImapCapabilities.SpecialUse | ImapCapabilities.XList)) != 0)
        {
            var special = imap.GetFolder(SpecialFolder.Sent);
            if (special != null) return special;
        }

        var all = await AllFoldersAsync(imap, ct);
        foreach (var name in SentNames)
        {
            var f = all.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                            || x.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (f != null) return f;
        }
        return all.FirstOrDefault(x => x.Name.Contains("sent", StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException(
                   $"Không tự tìm được thư mục đã gửi. Nhập tên thư mục trong Cài đặt mail. Có: {string.Join(", ", all.Select(x => x.FullName))}.");
    }

    private static async Task<List<IMailFolder>> AllFoldersAsync(ImapClient imap, CancellationToken ct)
    {
        var ns = imap.PersonalNamespaces.Count > 0 ? imap.PersonalNamespaces[0] : new FolderNamespace('/', "");
        return (await imap.GetFoldersAsync(ns, false, ct)).ToList();
    }

    private static async Task<string> FolderListAsync(ImapClient imap, CancellationToken ct) =>
        string.Join(", ", (await AllFoldersAsync(imap, ct)).Select(x => x.FullName));

    private static Task<SmtpClient> ConnectSmtpAsync(MailOptions m, CancellationToken ct) =>
        ConnectAsync(new SmtpClient(NewLogger(out var log)) { Timeout = 30_000 }, log, "SMTP", m.Host, m.Port,
            Security(m.Security), m, ct);

    // GroupWare: IMAP luôn dùng SSL (cổng 993).
    private static Task<ImapClient> ConnectImapAsync(MailOptions m, CancellationToken ct) =>
        ConnectAsync(new ImapClient(NewLogger(out var log)) { Timeout = 30_000 }, log, "IMAP", m.Host, m.ImapPort,
            m.ImapPort == 143 ? SecureSocketOptions.StartTlsWhenAvailable : SecureSocketOptions.SslOnConnect, m, ct);

    private static ProtocolLogger NewLogger(out MemoryStream log)
    {
        // Ghi lại hội thoại với máy chủ (mật khẩu bị che) để báo lỗi rõ ràng khi máy chủ trả về dữ liệu lạ.
        log = new MemoryStream();
        return new ProtocolLogger(log, leaveOpen: true) { RedactSecrets = true };
    }

    private static SecureSocketOptions Security(string value) =>
        Enum.TryParse<SecureSocketOptions>(value, true, out var s) ? s : SecureSocketOptions.Auto;

    /// <summary>Kết nối + đăng nhập SMTP hoặc IMAP (cùng cách xử lý lỗi).</summary>
    private static async Task<T> ConnectAsync<T>(T client, MemoryStream log, string proto, string host, int port,
        SecureSocketOptions security, MailOptions m, CancellationToken ct) where T : MailKit.MailService
    {
        try
        {
            await client.ConnectAsync(host, port, security, ct);
            // Máy chủ Hanbiro (GroupWare) quảng cáo CRAM-MD5 nhưng xử lý sai: trả "Auth Fail" không kèm mã lỗi.
            // Kết nối đã mã hóa SSL/TLS nên dùng PLAIN/LOGIN là an toàn; bỏ các cơ chế challenge-response.
            if (client.IsSecure)
            {
                client.AuthenticationMechanisms.Remove("CRAM-MD5");
                client.AuthenticationMechanisms.Remove("DIGEST-MD5");
            }
            if (!string.IsNullOrEmpty(m.User))
            {
                if (string.IsNullOrEmpty(m.Password))
                    throw new InvalidOperationException("Chưa nhập mật khẩu email.");
                await client.AuthenticateAsync(m.User, m.Password, ct);
            }
            return client;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ex is not InvalidOperationException)
        {
            client.Dispose();
            throw new InvalidOperationException(Explain(ex, proto, host, port, security, Tail(log)), ex);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Thông báo lỗi kết nối kèm gợi ý và phần cuối hội thoại với máy chủ.</summary>
    private static string Explain(Exception ex, string proto, string host, int port, SecureSocketOptions security, string trace)
    {
        var hint = "";
        var greeting = trace.Split('\n').FirstOrDefault(l => l.StartsWith("S: "))?[3..] ?? "";
        if (proto == "SMTP" && (greeting.StartsWith("* OK") || greeting.StartsWith("+OK")))
            hint = $" Cổng {port} là cổng nhận mail (IMAP/POP3), không phải SMTP. GroupWare dùng SMTP cổng 465.";
        else if (proto == "IMAP" && greeting.StartsWith("220"))
            hint = $" Cổng {port} là cổng SMTP, không phải IMAP. GroupWare dùng IMAP cổng 993.";
        else if (greeting.StartsWith("HTTP/") || greeting.StartsWith("<"))
            hint = " Máy chủ trả về trang web: kiểm tra lại tên máy chủ, cổng, hoặc proxy/phần mềm diệt virus đang chặn cổng mail.";
        else if (ex is SslHandshakeException)
            hint = proto == "SMTP"
                ? (security == SecureSocketOptions.SslOnConnect
                    ? " Lỗi bắt tay SSL: thử Bảo mật = STARTTLS với cổng 587."
                    : " Lỗi bắt tay SSL: thử Bảo mật = SSL/TLS với cổng 465.")
                : " Lỗi bắt tay SSL với cổng IMAP: GroupWare dùng 993 (SSL).";
        else if (ex is AuthenticationException || trace.Contains("Auth Fail", StringComparison.OrdinalIgnoreCase))
            hint = " Sai email hoặc mật khẩu, hoặc SMTP/IMAP đang bị tắt trong GroupWare (Mail › Settings › SMTP-POP3-IMAP).";
        else if (ex is SmtpProtocolException && security != SecureSocketOptions.SslOnConnect && port == 465)
            hint = " Cổng 465 cần Bảo mật = SSL/TLS.";

        var detail = string.IsNullOrWhiteSpace(trace) ? "" : $" | Hội thoại với máy chủ: {trace}";
        return $"{proto}: {ex.Message} ({host}:{port}, {security}).{hint}{detail}";
    }

    private static string Tail(MemoryStream log, int max = 600)
    {
        var text = Encoding.UTF8.GetString(log.ToArray()).Replace("\r", "").Trim();
        return text.Length <= max ? text : "…" + text[^max..];
    }
}
