import { useEffect, useRef, useState } from "react";
import { api } from "../api";

const PRESETS = [
  { id: "ksystem", label: "Ksystem GroupWare", host: "gw.ksystem.vn", port: 465, security: "SslOnConnect" },
  { id: "office365", label: "Microsoft 365 / Outlook", host: "smtp.office365.com", port: 587, security: "StartTls" },
  { id: "gmail", label: "Gmail / Google Workspace", host: "smtp.gmail.com", port: 587, security: "StartTls" },
  { id: "custom", label: "Máy chủ khác" },
];
const SECURITY = [
  { value: "StartTls", label: "STARTTLS (thường dùng cổng 587)" },
  { value: "SslOnConnect", label: "SSL/TLS (thường dùng cổng 465)" },
  { value: "StartTlsWhenAvailable", label: "STARTTLS nếu máy chủ hỗ trợ" },
  { value: "Auto", label: "Tự động" },
  { value: "None", label: "Không mã hóa" },
];

const splitEmails = (s) =>
  s
    .split(/[\n,;]+/)
    .map((x) => x.trim())
    .filter(Boolean);

const presetOf = (host) => PRESETS.find((p) => p.host && p.host === host)?.id ?? "custom";

/** Hộp thoại cài đặt mail: email + mật khẩu đăng nhập SMTP, người nhận, CC. */
export function SettingsPanel({ open, isNew, onClose, onSaved, onDeleted }) {
  const dialogRef = useRef(null);
  const [form, setForm] = useState(null);
  const [hasPassword, setHasPassword] = useState(false);
  const [showPass, setShowPass] = useState(false);
  const [busy, setBusy] = useState(null); // "save" | "test"
  const [msg, setMsg] = useState(null); // { kind, text, details }

  useEffect(() => {
    const d = dialogRef.current;
    if (!d) return;
    if (open && !d.open) d.showModal();
    if (!open && d.open) d.close();
  }, [open]);

  useEffect(() => {
    if (!open) return;
    setMsg(null);
    setShowPass(false);
    api
      .settings()
      .then((s) => {
        setHasPassword(s.hasPassword);
        setForm({
          employee: s.employee,
          team: s.team || "",
          fromName: s.fromName,
          user: s.user,
          password: s.password || "", // mật khẩu đã lưu, hiện dạng ẩn (bấm Hiện để xem)
          clearPassword: false,
          preset: s.host ? presetOf(s.host) : PRESETS[0].id,
          host: s.host || PRESETS[0].host,
          port: s.host ? s.port : PRESETS[0].port,
          security: s.host ? s.security : PRESETS[0].security,
          to: s.to.join("\n"),
          cc: s.cc.join("\n"),
          saveToSent: s.saveToSent,
          ccSelf: s.ccSelf || "none",
          imapPort: s.imapPort || 993,
          sentFolder: s.sentFolder || "",
        });
      })
      .catch((e) => setMsg({ kind: "error", text: `Không tải được cài đặt: ${e.message}` }));
  }, [open, isNew]);

  const set = (patch) => setForm((f) => ({ ...f, ...patch }));

  const choosePreset = (id) => {
    const p = PRESETS.find((x) => x.id === id);
    set(p.host ? { preset: id, host: p.host, port: p.port, security: p.security } : { preset: id });
  };

  const body = () => ({
    employee: form.employee,
    team: form.team,
    fromName: form.fromName,
    host: form.host,
    port: Number(form.port) || 0,
    security: form.security,
    user: form.user,
    password: form.password || null,
    clearPassword: form.clearPassword,
    to: splitEmails(form.to),
    cc: splitEmails(form.cc),
    saveToSent: form.saveToSent,
    ccSelf: form.ccSelf,
    imapPort: Number(form.imapPort) || 0,
    sentFolder: form.sentFolder,
  });

  const run = async (kind, fn) => {
    setBusy(kind);
    setMsg(null);
    try {
      await fn();
    } catch (e) {
      setMsg({ kind: "error", text: e.message, details: e.details });
    } finally {
      setBusy(null);
    }
  };

  const onTest = () =>
    run("test", async () => {
      const res = await api.testSettings(body());
      setMsg({ kind: "ok", text: res.message });
    });

  const onSubmit = (e) => {
    e.preventDefault();
    run("save", async () => {
      const saved = await api.saveSettings(body());
      setHasPassword(saved.hasPassword);
      onSaved(saved);
    });
  };

  const onDelete = () => {
    if (!window.confirm(`Xóa cài đặt mail của "${form.employee}" trên máy chủ?\nBáo cáo đã lưu vẫn giữ lại; cài đặt lại cùng tên là thấy lại.`)) return;
    run("save", async () => {
      await api.deleteSettings();
      onDeleted(form.employee);
    });
  };

  const isGmail = form?.host === "smtp.gmail.com";
  const isKsystem = form?.host === "gw.ksystem.vn";

  return (
    <dialog ref={dialogRef} className="dialog" onClose={onClose} onCancel={onClose} aria-labelledby="settings-title">
      <form onSubmit={onSubmit} className="dialog-body">
        <header className="dialog-head">
          <h2 id="settings-title">{isNew ? "Cài đặt người gửi" : `Cài đặt mail – ${form?.employee ?? ""}`}</h2>
          <button type="button" className="btn btn-quiet" aria-label="Đóng" onClick={onClose}>
            ✕
          </button>
        </header>

        {isNew && (
          <p className="hint">
            Trình duyệt này chưa có người gửi. Nếu tên nhân viên đã từng được cài đặt (đổi máy, xóa cookie…), cài đặt cũ sẽ
            được ghi đè bằng thông tin bạn nhập và báo cáo cũ hiện lại; để trống mật khẩu thì giữ mật khẩu đã lưu.
          </p>
        )}

        {!form ? (
          <p className="loading">{msg ? msg.text : "Đang tải…"}</p>
        ) : (
          <>
            <fieldset>
              <legend>Người gửi</legend>
              <div className="grid-2">
                <label className="field">
                  <span>Nhóm (Team)</span>
                  <input required value={form.team} placeholder="DevHCM" onChange={(e) => set({ team: e.target.value })} />
                </label>
                <label className="field">
                  <span>Tên nhân viên</span>
                  <input required value={form.employee} placeholder="VoQuocAn" onChange={(e) => set({ employee: e.target.value })} />
                </label>
                <p className="hint grid-full">
                  Tên file báo cáo: <b>Hour_Report_{form.team.trim() || "DevHCM"}_{form.employee.trim() || "VoQuocAn"}_yyyyMMdd_17H.xlsx</b>
                </p>
                <label className="field">
                  <span>Email đăng nhập</span>
                  <input
                    type="email"
                    required
                    autoComplete="username"
                    value={form.user}
                    placeholder="ten@ksystem.vn"
                    onChange={(e) => set({ user: e.target.value })}
                  />
                </label>
                <div className="field">
                  <label htmlFor="smtp-pass">Mật khẩu</label>
                  <div className="pass">
                    <input
                      id="smtp-pass"
                      type={showPass ? "text" : "password"}
                      autoComplete="current-password"
                      value={form.password}
                      disabled={form.clearPassword}
                      placeholder="Nhập mật khẩu"
                      onChange={(e) => set({ password: e.target.value })}
                    />
                    <button type="button" className="link" onClick={() => setShowPass((v) => !v)}>
                      {showPass ? "Ẩn" : "Hiện"}
                    </button>
                  </div>
                  {hasPassword && (
                    <label className="check">
                      <input
                        type="checkbox"
                        checked={form.clearPassword}
                        onChange={(e) => set({ clearPassword: e.target.checked, password: "" })}
                      />
                      Xóa mật khẩu đã lưu
                    </label>
                  )}
                </div>
                <label className="field">
                  <span>Tên hiển thị khi gửi</span>
                  <input value={form.fromName} placeholder="Võ Quốc An" onChange={(e) => set({ fromName: e.target.value })} />
                </label>
              </div>
              {isKsystem && (
                <p className="hint">
                  Mật khẩu là mật khẩu đăng nhập GroupWare/webmail (hoặc App password nếu đã tạo). Cần bật{" "}
                  <b>Mail › Settings › SMTP-POP3-IMAP › Use SMTP/IMAP = Enable</b>; không đăng nhập quá 32 ngày sẽ bị tự tắt.
                </p>
              )}
              {isGmail && (
                <p className="hint">Gmail cần dùng App Password (Mật khẩu ứng dụng), không dùng mật khẩu đăng nhập thường.</p>
              )}
            </fieldset>

            <fieldset>
              <legend>Người nhận</legend>
              <div className="grid-2">
                <label className="field">
                  <span>Gửi tới (mỗi dòng 1 email)</span>
                  <textarea rows={3} required value={form.to} placeholder="devreport@ksystem.vn" onChange={(e) => set({ to: e.target.value })} />
                </label>
                <label className="field">
                  <span>CC (không bắt buộc)</span>
                  <textarea rows={3} value={form.cc} onChange={(e) => set({ cc: e.target.value })} />
                </label>
                {splitEmails(form.cc).some((e) => e.toLowerCase() === form.user.trim().toLowerCase()) && form.user.trim() && (
                  <p className="hint grid-full">
                    Email của bạn trong ô CC sẽ được bỏ qua. Nhận bản sao báo cáo theo mục <b>CC về chính mình</b> bên dưới.
                  </p>
                )}
                {splitEmails(form.to).some((e) => e.toLowerCase() === form.user.trim().toLowerCase()) && form.user.trim() && (
                  <p className="hint grid-full">
                    Email của bạn đang nằm trong ô Gửi tới nên bạn sẽ nhận <b>tất cả</b> báo cáo, bất kể mục CC về chính mình.
                  </p>
                )}
                <label className="field">
                  <span>CC về chính mình ({form.user || "email đăng nhập"})</span>
                  <select value={form.ccSelf} onChange={(e) => set({ ccSelf: e.target.value })}>
                    <option value="none">Không CC</option>
                    <option value="last">1 báo cáo cuối ngày (17H, đủ cả ngày)</option>
                    <option value="all">Cả 8 báo cáo trong ngày</option>
                  </select>
                </label>
              </div>
            </fieldset>

            {/* Máy chủ SMTP/IMAP dùng mặc định GroupWare (gw.ksystem.vn 465/993) nên ẩn đi; giá trị vẫn gửi khi lưu. */}
            <div style={{ display: "none" }}>
            <fieldset>
              <legend>Máy chủ gửi mail (SMTP)</legend>
              <div className="grid-2">
                <label className="field">
                  <span>Loại tài khoản</span>
                  <select value={form.preset} onChange={(e) => choosePreset(e.target.value)}>
                    {PRESETS.map((p) => (
                      <option key={p.id} value={p.id}>
                        {p.label}
                      </option>
                    ))}
                  </select>
                </label>
                <label className="field">
                  <span>Máy chủ</span>
                  <input value={form.host} onChange={(e) => set({ host: e.target.value, preset: presetOf(e.target.value) })} />
                </label>
                <label className="field">
                  <span>Cổng</span>
                  <input type="number" min="1" max="65535" value={form.port} onChange={(e) => set({ port: e.target.value })} />
                </label>
                <label className="field">
                  <span>Bảo mật</span>
                  <select value={form.security} onChange={(e) => set({ security: e.target.value })}>
                    {SECURITY.map((s) => (
                      <option key={s.value} value={s.value}>
                        {s.label}
                      </option>
                    ))}
                  </select>
                </label>
              </div>
            </fieldset>

            <fieldset>
              <legend>Lưu thư đã gửi</legend>
              <label className="check">
                <input type="checkbox" checked={form.saveToSent} onChange={(e) => set({ saveToSent: e.target.checked })} />
                Lưu bản sao mỗi báo cáo vào thư mục đã gửi (Sent) của hộp thư, qua IMAP
              </label>
              {form.saveToSent && (
                <div className="grid-2" style={{ marginTop: 10 }}>
                  <label className="field">
                    <span>Cổng IMAP (SSL)</span>
                    <input type="number" min="1" max="65535" value={form.imapPort} onChange={(e) => set({ imapPort: e.target.value })} />
                  </label>
                  <label className="field">
                    <span>Tên thư mục (để trống: tự tìm)</span>
                    <input value={form.sentFolder} placeholder="Sent" onChange={(e) => set({ sentFolder: e.target.value })} />
                  </label>
                </div>
              )}
              <p className="hint">
                Gửi qua SMTP không tự lưu vào hộp thư đã gửi; app đăng nhập IMAP ({form.host}) bằng cùng tài khoản để lưu bản sao,
                giống Outlook. Bấm Thử đăng nhập để xem thư mục sẽ dùng.
              </p>
            </fieldset>

            <p className="hint">Mật khẩu được mã hóa khi lưu trên máy chủ và không hiển thị lại trên trang này.</p>
            </div>

            {msg && (
              <div className={`toast toast-${msg.kind}`} role="status">
                <p>{msg.text}</p>
                {msg.details?.length > 0 && (
                  <ul>
                    {msg.details.map((d) => (
                      <li key={d}>{d}</li>
                    ))}
                  </ul>
                )}
              </div>
            )}

            <footer className="dialog-foot">
              <button type="button" className="btn" disabled={!!busy} onClick={onTest}>
                {busy === "test" ? "Đang thử…" : "Thử đăng nhập"}
              </button>
              {!isNew && form.employee && (
                <button type="button" className="btn btn-quiet" disabled={!!busy} onClick={onDelete}>
                  Xóa người dùng
                </button>
              )}
              <span className="spacer" />
              <button type="button" className="btn btn-quiet" onClick={onClose}>
                Hủy
              </button>
              <button type="submit" className="btn btn-primary" disabled={!!busy}>
                {busy === "save" ? "Đang lưu…" : "Lưu cài đặt"}
              </button>
            </footer>
          </>
        )}
      </form>
    </dialog>
  );
}
