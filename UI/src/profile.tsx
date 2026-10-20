import React from "react";
import { avatarColor, CAT_COLOR, cmd, type CommentRow, type UiState } from "./api";
import { C, IconClose, IconComment, IconPencil, IconUpload, IconWarning } from "./icons";
import { Translate } from "./l10n";
import { Card } from "./browse";

/**
 * 个人页（需求 4：识别到已登录，点账号按钮就该到这里，而不是平台的资料页）。
 *
 * **v0.13.0 需求 4 改版**（作者原话）：「个人页的草稿箱板块就去掉吧，左边是『我发布的』，
 * 右边是『我评论的』（可以点击评论前往评论的蓝图界面）。所有草稿都只保存在本地，
 * 也只能从首页的草稿箱入口点进去。」
 *
 * 于是这一屏只剩两样东西：
 *  · 左：我发布的（工坊上作者键等于本机键的那些卡片）；
 *  · 右：我评论过的那些蓝图（点一下进那张的详情页）。
 *
 * 三条纪律照旧：
 *  · **草稿箱不在这里**：它只有一个入口（首页左下角那颗），两处各摆一份迟早分叉；
 *  · 玩家账号本身不显示：只出现「署名 + 16 位用户ID」，没有 Paradox 账号名 / 邮箱 / SteamID；
 *  · 退出登录之后这一屏**没有任何账号信息**（v0.13.0 需求 2）：头像、ID、两栏全部收起，
 *    只留一句「未登录」和一颗登录按钮。
 *
 * 「我评论的」那一栏的正文摘要是本机账本记的（服务器收下时写的），**不是服务器那份真值** ——
 * 真值在详情页的评论区里（进详情会重新拉）。所以这一栏只见导航作用，不做任何数字声明。
 */

/** 「我评论的」一行：摘要 + 时间 + 点进详情。 */
const CommentItem = ({ row, t, now }: { row: CommentRow; t: Translate; now: number }) => {
  const it = row.item;
  const name = it ? it.name : t("COMMENT_GONE");
  const ago = row.agoUnit ? t("AGO_" + row.agoUnit.toUpperCase(), { n: row.agoN }) : "";
  const color = it ? CAT_COLOR[((it.cats || "").split(",")[0] || "").trim()] || C.accent : C.dim;
  return (
    <div className={"bph-cm" + (it ? "" : " bph-cm-gone")} onClick={() => { if (it) cmd("detail", it.id); }}>
      <span className="bph-cm-bar" style={{ background: color }} />
      <div className="bph-cm-body">
        <div className="bph-cm-h">
          <span className="bph-cm-name" title={name}>{name}</span>
          {ago ? <span className="bph-cm-when">{ago}</span> : null}
        </div>
        <div className="bph-cm-text" title={row.body}>{row.body}</div>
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
  const mine = (p && p.mine) || [];
  const comments = (p && p.comments) || [];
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
            v0.13.0 需求 2：C# 那边未登录时把 author/authorId 都发空串了，这里再兜一层同义判据。 */}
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
          这样两栏的**内宽**也相等 —— 只给一栏加 margin-right 的话，右边那栏会窄 18rem，卡片列数都可能不一致。

          v0.13.0 需求 4：左「我发布的」、右「我评论的」。草稿箱不在这里（首页左下角那一个入口）。 */}
      <div className="bph-p-cols">
        <div className="bph-p-col bph-p-col-l">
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
                <Card key={it.id} it={it} t={t} lang={st.lang} del={st.writeOn ? "mine" : undefined} />))}</div>}
        </div>

        <div className="bph-p-col bph-p-col-r">
          <div className="bph-sec-h"><IconComment size={14} /><span>{t("PROFILE_COMMENTS", { n: String(comments.length) })}</span></div>
          <div className="bph-p-note">{t("PROFILE_COMMENTS_NOTE")}</div>
          {!signed
            ? <div className="bph-p-empty">{t("PROFILE_NEED_LOGIN")}</div>
            : comments.length === 0
              ? <div className="bph-p-empty">{t("PROFILE_COMMENTS_EMPTY")}</div>
              : <div className="bph-cm-list">{comments.map((c) => (
                // 一行一条：点它进那张蓝图的详情页（详情里会向服务器重新拉评论区真值）
                <CommentItem key={c.bpId} row={c} t={t} now={Date.now()} />))}</div>}
        </div>
      </div>
    </div>
  );
};
