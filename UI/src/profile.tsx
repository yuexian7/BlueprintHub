import React from "react";
import { avatarColor, CAT_COLOR, cmd, type DraftRow, type UiState } from "./api";
import { C, IconClose, IconDownload, IconOutbox, IconPencil, IconTrash, IconUpload, IconWarning } from "./icons";
import { Translate } from "./l10n";
import { Card, CoverPlaceholder } from "./browse";

/**
 * 个人页（需求 4：识别到已登录，点账号按钮就该到这里，而不是平台的资料页）。
 *
 * 0.8.0 的三条改动：
 *  · 需求 5：草稿箱与「我发布的」**各占一半**，两边都排成**一排两张**的卡片 ——
 *    和首页那套是同一个形状、同一个组件（browse.Card），玩家学一次就会用。
 *    每一项都能点：草稿点进上传视图接着改，已发布的点进详情页。
 *    以前草稿箱是一行行文字表格，看着像日志而不像「我的东西」。
 *  · 需求 9：这一屏有「退出登录」，而且是**二次确认**之后才退（退的是整个游戏的平台账号，不假装只退模组）。
 *  · 需求 10：「改昵称」那颗按钮改叫「编辑」；用户ID 与它的值同排显示（不再一行标签一行值）。
 *
 * 玩家账号本身不在这里显示：只出现「署名 + 16 位用户ID」，不出现 Paradox 账号名 / 邮箱 / SteamID。
 */

const fmtBytes = (n: number): string => {
  if (!n || n < 1024) return String(n) + " B";
  if (n < 1048576) return (n / 1024).toFixed(0) + " KB";
  return (n / 1048576).toFixed(2) + " MB";
};

/**
 * 一张草稿卡片：借用首页那张卡的**同一套 class**（bph-card / bph-cover / bph-strip / bph-foot），
 * 差别只有两处 —— 右下角那个数换成本地文件的字节数（草稿没有跨玩家的数可讲），
 * 以及点开的目标是上传视图而不是详情页。
 * 「待上架」那枚标记说的是本机真存在的一个文件（pending-publish.json），
 * 也就是「按过上传工坊、等作者搬运」，不等于「已经上架」—— 话不能说满（需求 4 的口径）。
 *
 * v0.11.0 需求 1：封面右下角（面积那一排）那颗垃圾桶。删的是**本机那一份草稿**，
 * 走 `cmd("del", "draft:<bpId>")` → C# 弹二次确认 → UploadService.RemoveDraft。
 * 已经按过「上传工坊」（queued）的那份也照删：投递队列里那条记录由作者侧的 ingest 按
 * 「找不到目录」自然跳过（这条口径写在 RemoveDraft 的注释里，界面上不多解释）。
 */
const DraftCard = ({ d, t }: { d: DraftRow; t: Translate }) => {
  const color = CAT_COLOR[(d.category || "").trim()] || C.accent;
  const missing = d.missing > 0;
  return (
    <div className="bph-card" onClick={() => cmd("upform", "draft:" + d.bpId)} title={t("DRAFT_OPEN_TIP")}>
      <div className="bph-cover">
        {d.cover ? <img src={d.cover} alt="" /> : <CoverPlaceholder cats={d.category || ""} id={d.bpId} />}
        <span className="bph-catbar" style={{ background: color }} />
        <div className="bph-strip">
          <span className="bph-area">{t("CARD_AREA_U", { u: String(d.areaU || 0) })}</span>
          {missing
            ? <div className="bph-stat" title={t("DUPLOAD_PARTIAL", { n: String(d.missing) })}>
              <IconWarning size={13} color={C.action} />
              <span className="bph-stat-n">{String(d.missing)}</span>
            </div>
            : null}
          {d.queued === "1" ? <span className="bph-tag"><span>{t("DRAFT_QUEUED")}</span></span> : null}
          <button type="button" className="bph-del" title={t("DEL_TIP_DRAFT")}
            onClick={(e) => { e.stopPropagation(); cmd("del", "draft:" + d.bpId); }}>
            <IconTrash size={13} />
          </button>
        </div>
      </div>
      <div className="bph-foot">
        <span className="bph-name" title={d.name}>{d.name}</span>
        <span className="bph-by"><span>{d.category ? t("CAT_" + d.category) : t("CAT_all")}</span></span>
        <span className="bph-when">{fmtBytes(d.bytes)}</span>
      </div>
    </div>
  );
};

const NickRow = ({ t, nick, editing, draft, setDraft, setEditing, save }: {
  t: Translate; nick: string; editing: boolean; draft: string;
  setDraft: (v: string) => void; setEditing: (v: boolean) => void; save: () => void;
}) => {
  if (editing) {
    return (
      <div className="bph-nick-edit">
        <input
          className="bph-input bph-nick-in" type="text" value={draft} maxLength={48}
          placeholder={t("NICK_PLACEHOLDER")} title={t("NICK_RULE")}
          onInput={(e: any) => setDraft(String(e?.target?.value ?? ""))}
          onChange={(e: any) => setDraft(String(e?.target?.value ?? ""))}
          onKeyDown={(e: any) => { if (e && e.key === "Enter") save(); }}
        />
        <button type="button" className="bph-btn bph-btn-main" onClick={save}><span>{t("NICK_SAVE")}</span></button>
        <button type="button" className="bph-btn" onClick={() => { setDraft(nick); setEditing(false); }}>
          <IconClose size={12} /><span>{t("NICK_CANCEL")}</span>
        </button>
      </div>
    );
  }
  return (
    <div className="bph-p-namerow">
      <div className="bph-p-name">{nick || t("ANONYMOUS")}</div>
      {/* 需求 10：这颗从「改昵称」改叫「编辑」—— 它就在这块名字旁边，不必再说一遍改什么 */}
      <button type="button" className="bph-btn bph-nick-btn" title={t("NICK_EDIT_TIP")}
        onClick={() => setEditing(true)}>
        <IconPencil size={12} /><span>{t("NICK_EDIT")}</span>
      </button>
    </div>
  );
};

export const ProfileBody = ({ st, t }: { st: UiState; t: Translate }) => {
  const p = st.profile;
  const acc = st.account;
  const drafts = (p && p.drafts) || [];
  const mine = (p && p.mine) || [];
  const nick = (p && p.nick) || (acc?.author || "");
  // 需求 9：登出之后这两栏都不能用。判据取 C# 那份（signedIn），不是前端自己记的旧登录态
  const signed = p?.signedIn !== false && !!(acc && acc.loggedIn);
  const [editing, setEditing] = React.useState(false);
  const [draft, setDraft] = React.useState(nick);
  React.useEffect(() => { if (!editing) setDraft(nick); }, [nick, editing]);
  const save = () => { cmd("nick", draft); setEditing(false); };
  const server = (p && p.serverName) || "";
  const pending = !!(p && p.nickPending);

  return (
    <div className="bph-profile">
      <div className="bph-p-head">
        {/* 需求 8：头像 = 纯色底 + 署名首字母大写。平台头像不再取，所有玩家的头像由同一个算法画出来。
            v0.12.0 需求 2：**没登录就没有身份**（作者原话「退出登录后就没有个人数据了」）——
            头像的色底与首字母都不许再取 nick / authorId 之类的旧值，一律画默认那个问号。
            以前这里 `nick || acc?.authorId || "?"` 一路兜下去，退出登录之后盘上那份 author.json
            虽然还在缓存里，头像就照着它把首字母画了出来 —— 那就是玩家看到的「退了还留着」。 */}
        <div className="bph-p-ava" style={{ background: avatarColor(signed ? (nick || acc?.authorId || "") : "") }}>
          <span>{signed ? (nick || acc?.authorId || "?").substr(0, 1).toUpperCase() : "?"}</span>
        </div>
        <div className="bph-p-id">
          {signed
            ? <NickRow t={t} nick={nick} editing={editing} draft={draft} setDraft={setDraft} setEditing={setEditing} save={save} />
            : <div className="bph-p-name">{t("PROFILE_NOT_SIGNED_IN")}</div>}
          {/* 需求 10：用户ID 的标签与值同一排（标签在左、值紧跟），不再各占一行。
              v0.12.0 需求 2：这一行也是**账号数据**（那串 id 就是「我本机的身份」），
              未登录时整行不出现 —— 留着它就是「退了还留着一串个人数据」。 */}
          {signed ? <div className="bph-p-key">{t("PROFILE_KEY")}<span className="bph-p-mono">{acc?.authorId || "—"}</span></div> : null}
          {!signed
            ? <div className="bph-p-server bph-p-dim"><span>{t("PROFILE_NEED_LOGIN")}</span></div>
            : server && server === nick
              ? <div className="bph-p-server bph-p-server-ok"><span>{t("NICK_SERVER_OK", { name: server })}</span></div>
              : server
                ? <div className="bph-p-server"><span>{t("NICK_SERVER_WAIT", { name: server })}</span></div>
                : pending
                  ? <div className="bph-p-server"><span>{t("NICK_SERVER_WAIT_NONE")}</span></div>
                  : <div className="bph-p-server bph-p-dim"><span>{t("NICK_SERVER_NONE")}</span></div>}
        </div>
        <div className="bph-p-ops">
          {signed
            ? <button type="button" className="bph-btn bph-btn-ghost" title={t("LOGOUT_TIP")} onClick={() => cmd("logout")}>
              <span>{t("BTN_LOGOUT")}</span>
            </button>
            : <button type="button" className="bph-btn bph-btn-main" title={t("ACCOUNT_LOGIN_TIP")} onClick={() => cmd("account")}>
              <span>{t("ACCOUNT_LOGIN")}</span>
            </button>}
        </div>
      </div>

      {/* 需求 5：两栏各 50%。flex:1 1 0（等分基准）+ 中缝各出一半（col-l 出右 9、col-r 出左 9），
          这样两栏的**内宽**也相等 —— 只给一栏加 margin-right 的话，右边那栏会窄 18rem，卡片列数都可能不一致。 */}
      <div className="bph-p-cols">
        <div className="bph-p-col bph-p-col-l">
          <div className="bph-sec-h"><IconOutbox size={14} /><span>{t("PROFILE_DRAFTS", { n: String(drafts.length) })}</span></div>
          <div className="bph-p-note">{t("PROFILE_DRAFT_NOTE", { max: String(p?.draftKeep || 12) })}</div>
          {!signed
            ? <div className="bph-p-empty">{t("PROFILE_NEED_LOGIN")}</div>
            : drafts.length === 0
              ? <div className="bph-p-empty">{t("PROFILE_DRAFTS_EMPTY")}</div>
              : <div className="bph-p-grid">{drafts.map((d) => <DraftCard key={d.bpId} d={d} t={t} />)}</div>}
        </div>

        <div className="bph-p-col bph-p-col-r">
          <div className="bph-sec-h"><IconUpload size={14} /><span>{t("PROFILE_MINE", { n: String(mine.length) })}</span></div>
          <div className="bph-p-note">{t("PROFILE_MINE_NOTE")}</div>
          {!signed
            ? <div className="bph-p-empty">{t("PROFILE_NEED_LOGIN")}</div>
            : mine.length === 0
              ? <div className="bph-p-empty">{t("PROFILE_MINE_EMPTY")}</div>
              : <div className="bph-p-grid">{mine.map((it) => (
                // v0.11.0 需求 2 的边界：「下架」走的是 Worker 那条写路径，**没部署时这颗按下去只会失败**
                // （C# 那边 Enqueue 直接 return，什么都发不出去）。所以这一池的删除键跟着 writeOn 走 ——
                // 作者定案「部署前不给玩家看半成品」，而一颗只会给假回执的按钮比没有按钮更糟。
                // 草稿与本机那两份是**真的删得掉**的（在本机文件上），不受这条影响。
                <Card key={it.id} it={it} t={t} lang={st.lang} del={st.writeOn ? "mine" : undefined} />))}</div>}
        </div>
      </div>
    </div>
  );
};
