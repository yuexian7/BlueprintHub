import React from "react";
import { cmd, type UiState } from "./api";
import { IconOutbox, IconUpload, IconWarning, IconPencil, IconClose } from "./icons";
import { CAT_COLOR } from "./api";
import { Translate } from "./l10n";

/**
 * 本模组的个人页（需求 4：识别到已登录，点账号按钮就该到这里，而不是平台的资料页）。
 *
 * 三块内容：
 *  · 署名（昵称）+ 用户ID：昵称可改（0.6.0），本机立刻生效，之后每张蓝图的 authorName 就是它；
 *    「上服务器」走作者搬运那条路（ingest-draft 发布成 profiles/<用户ID>.json），客户端零凭据 ——
 *    所以这里把「工坊上的署名」读回来对照显示，玩家看得见同步到哪一步了。
 *  · 草稿箱 = 模组生成过、还没投递的蓝图（UploadService 写进 ModsData 的那些目录）
 *  · 我发布的 = 工坊目录里作者键等于本机作者键的那些条目
 * 玩家账号本身不在这里显示：只出现「署名 + 16 位用户ID」，不出现 Paradox 账号名 / 邮箱 / SteamID。
 */

const fmtBytes = (n: number): string => {
  if (!n || n < 1024) return String(n) + " B";
  if (n < 1048576) return (n / 1024).toFixed(0) + " KB";
  return (n / 1048576).toFixed(2) + " MB";
};

const DraftRow = ({ bpId, name, category, path, bytes, missing, createdAt, t }:
  { bpId: string; name: string; category: string; path: string; bytes: number; missing: number; createdAt: string; t: Translate }) => (
  <div className="bph-draft">
    <div className="bph-draft-l">
      {/* 玩家自己填的名字：原样显示，不进词条、不经翻译（需求 5） */}
      <span className="bph-draft-n">{name}</span>
      <span className="bph-draft-m">{category ? t("CAT_" + category) : category} · {fmtBytes(bytes)} · {createdAt}</span>
      <span className="bph-draft-p" title={path}>{path}</span>
    </div>
    <div className="bph-draft-r">
      {missing > 0 ? <span className="bph-draft-warn"><IconWarning size={12} /><span>{t("DUPLOAD_PARTIAL", { n: String(missing) })}</span></span> : null}
      <span className="bph-chip bph-chip-flat">{bpId.substr(0, 10)}</span>
    </div>
  </div>
);

export const ProfileBody = ({ st, t }: { st: UiState; t: Translate }) => {
  const p = st.profile;
  const acc = st.account;
  const drafts = (p && p.drafts) || [];
  const mine = (p && p.mine) || [];
  const nick = (p && p.nick) || (acc?.author || "");
  const [editing, setEditing] = React.useState(false);
  const [draft, setDraft] = React.useState(nick);
  React.useEffect(() => { if (!editing) setDraft(nick); }, [nick, editing]);
  const save = () => { cmd("nick", draft); setEditing(false); };
  const server = (p && p.serverName) || "";
  const pending = !!(p && p.nickPending);
  return (
    <div className="bph-profile">
      <div className="bph-p-head">
        <div className="bph-p-ava"><span>{(nick || acc?.authorId || "?").substr(0, 1).toUpperCase()}</span></div>
        <div className="bph-p-id">
          {editing ? (
            <div className="bph-nick-edit">
              <input className="bph-input bph-nick-in" type="text" value={draft} maxLength={48}
                onInput={(e: any) => setDraft(String(e?.target?.value ?? ""))}
                onChange={(e: any) => setDraft(String(e?.target?.value ?? ""))} />
              <button type="button" className="bph-btn bph-btn-main" onClick={save}><span>{t("NICK_SAVE")}</span></button>
              <button type="button" className="bph-btn" onClick={() => { setDraft(nick); setEditing(false); }}>
                <IconClose size={12} /><span>{t("NICK_CANCEL")}</span>
              </button>
            </div>
          ) : (
            <div className="bph-p-namerow">
              <div className="bph-p-name">{nick || t("ANONYMOUS")}</div>
              <button type="button" className="bph-btn bph-nick-btn" title={t("NICK_EDIT")}
                onClick={() => setEditing(true)}>
                <IconPencil size={12} /><span>{t("NICK_EDIT")}</span>
              </button>
            </div>
          )}
          <div className="bph-p-key">{t("PROFILE_KEY")}<span className="bph-p-mono">{acc?.authorId || "—"}</span></div>
          {/* 0.6.0：工坊上那份署名读回来对照 —— 玩家看得见「上服务器」走到哪一步 */}
          {server && server === nick
            ? <div className="bph-p-server bph-p-server-ok"><span>{t("NICK_SERVER_OK", { name: server })}</span></div>
            : server
              ? <div className="bph-p-server"><span>{t("NICK_SERVER_WAIT", { name: server })}</span></div>
              : pending
                ? <div className="bph-p-server"><span>{t("NICK_SERVER_WAIT_NONE")}</span></div>
                : <div className="bph-p-server bph-p-dim"><span>{t("NICK_SERVER_NONE")}</span></div>}
          <div className="bph-p-sign">{acc?.loggedIn ? t("PROFILE_SIGNED_IN") : t("PROFILE_NOT_SIGNED_IN")}</div>
        </div>
      </div>

      <div className="bph-p-cols">
        <div className="bph-p-col">
          <div className="bph-sec-h"><IconOutbox size={14} /><span>{t("PROFILE_DRAFTS", { n: String(drafts.length) })}</span></div>
          {/* 保留几张由 C# 说（UploadService.KEEP_DRAFTS）；这里以前拿 st.maxItems = 目录封顶 400，是一句假话 */}
          <div className="bph-p-note">{t("PROFILE_DRAFT_NOTE", { max: String(p?.draftKeep || 12) })}</div>
          {drafts.length === 0
            ? <div className="bph-p-empty">{t("PROFILE_DRAFTS_EMPTY")}</div>
            : drafts.map((d) => (
              <DraftRow key={d.bpId} bpId={d.bpId} name={d.name} category={d.category} path={d.path}
                bytes={d.bytes} missing={d.missing} createdAt={d.createdAt} t={t} />))}
        </div>

        <div className="bph-p-col">
          <div className="bph-sec-h"><IconUpload size={14} /><span>{t("PROFILE_MINE", { n: String(mine.length) })}</span></div>
          <div className="bph-p-note">{t("PROFILE_MINE_NOTE")}</div>
          {mine.length === 0
            ? <div className="bph-p-empty">{t("PROFILE_MINE_EMPTY")}</div>
            : mine.map((it) => (
              <div key={it.id} className="bph-mine" onClick={() => cmd("detail", it.id)}>
                <span className="bph-mine-dot" style={{ background: CAT_COLOR[(it.cats || "").split(",")[0]] || "#4bc3f1" }} />
                <span className="bph-mine-n">{it.name}</span>
                <span className="bph-mine-s">{it.downloads} · {it.likes}</span>
              </div>))}
        </div>
      </div>
    </div>
  );
};
