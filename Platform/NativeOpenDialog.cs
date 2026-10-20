using System;
using System.IO;
using System.Threading;
using BlueprintHub.Bpc;

namespace BlueprintHub.Platform
{
    /// <summary>
    /// Windows 原生「打开文件」对话框（v0.10.0 需求 12：作者要「从**资源管理器**一次选多张」，
    /// 不是游戏内部那套文件浏览器，也不是面板里自己列一份截图目录）。
    ///
    /// 为什么用 <c>System.Windows.Forms.OpenFileDialog</c> 而不是自己 P/Invoke <c>GetOpenFileNameW</c>：
    ///  · 那条 API 的 <c>OPENFILENAME</c> 结构体字段顺序/对齐我记不准，而**结构体布局写错就是内存破坏** ——
    ///    表现不会是「弹不出来」，而是游戏随机崩，正好撞在《CS2 Mod Safety》第 1 条（稳定性优先）上。
    ///  · WinForms 那个包装是微软自己实现同一批 P/Invoke 的成品，且本机游戏目录里
    ///    **确实带着 <code>Cities2_Data\Managed\System.Windows.Forms.dll</code>**（2026-10-13 列目录实测，
    ///    同时带 System.Drawing.dll）⇒ 引用它不给玩家增加任何下载物，运行时一定能解析到。
    ///  · 它底层走的就是 <c>GetOpenFileNameW</c> + <c>OFN_EXPLORER</c>，画出来的**就是资源管理器那一层**，
    ///    标题与按钮由 Windows 按玩家的系统语言显示（不是我们造句，也就绕开了「面板文案必须走词条」那条纪律）。
    ///
    /// <b>v0.11.0 需求 8 的根因就写在这一次的实机日志里</b>（Player.log 连三条）：
    /// 「选择文件：调用线程不是 STA，已拒绝」。FACT（本机实测）：CS2 的主线程是 **MTA**，
    /// 而 WinForms 的模态消息循环必须挂在 STA 线程上 —— 0.10.0 那句「OnCmd 正是主线程跑的路径，
    /// 不需要跨线程调度」把前提搞反了，所以那颗按钮在**任何**玩家机器上都弹不出来。
    /// 现在的做法：对话框开在一条**自建的 STA 线程**上（<see cref="BeginPick"/>），
    /// 结果放进一个锁保护的一次性槽位（<see cref="TakeResult"/>），主线程在每帧的 GetState 里取。
    /// 好处：游戏帧不再被模态循环冻住（0.10.0 就算能弹也是整个游戏停帧），
    /// 代价：从点击到图进表单之间界面是活的 —— 槽位没结果时界面保持原样，不需要额外状态。
    ///
    /// 三条纪律：
    ///  · **不改变游戏进程的工作目录**：<c>RestoreDirectory = true</c>。
    ///    默认值是 false，即选完文件把进程 CWD 留在玩家打开的那个文件夹 —— 那会改变游戏里所有相对路径的解析，
    ///    属于「我们没写存档却动了进程全局状态」那一类，绝不允许。
    ///  · **任何失败都只回一句提示**：取消、异常、拿不到名字，一律回 null/空，由调用方给 <c>SHOT_FAIL</c>，
    ///    表单其余部分维持原样（这条与 0.9.0 那一路的兜底口径一致）。
    ///  · **后台线程只做对话框与路径字符串**：AddShot 那一步（读盘、拷副本）永远留在主线程做 ——
    ///    它会 Bump 前端绑定，而绑定只许主线程碰。
    /// </summary>
    public static class NativeOpenDialog
    {
        /// <summary>文件类型那一栏的字面：**只写格式名，不写句子**（PNG / JPEG 是术语词，任何语言的 Windows 都这么叫）。</summary>
        private const string FILTER_IMAGES = "PNG / JPEG (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg";

        /// <summary>同一条过滤条件拆成两段，给 <see cref="ExplorerDialog"/>（它要 name / spec 分开传）。</summary>
        private const string FILTER_NAME = "PNG / JPEG (*.png;*.jpg;*.jpeg)";
        private const string FILTER_SPEC = "*.png;*.jpg;*.jpeg";

        private static readonly object s_Gate = new object();
        private static bool s_Busy;               // 有一条对话框在飞：不叠第二颗
        private static string[] s_Result;         // null = 取消/失败；数组 = 选中的（可能为空）
        private static bool s_HasResult;
        private static string s_UsedDir = string.Empty;   // 这一次真正打开在哪个目录（下次从这里开）

        /// <summary>上一次收件玩家实际用的目录（内存里留着就够：跨会话不记，免得哪天记错目录更烦人）。</summary>
        public static string LastDir { get { lock (s_Gate) return s_UsedDir; } }

        /// <summary>有没有一条对话框正开着（前端据此把那颗按钮置灰，不给连点的机会）。</summary>
        public static bool Busy { get { lock (s_Gate) return s_Busy; } }

        /// <summary>
        /// 起一条 STA 线程弹对话框，**立刻返回**。结果之后由主线程 <see cref="TakeResult"/> 取一次。
        /// 已经在飞时什么都不做（一次只开一个对话框，这是 Windows 自己的规矩，也是玩家看得懂的规矩）。
        /// </summary>
        /// <param name="initialDir">起始目录：玩家上次用过的优先，其次由调用方算好传进来。</param>
        /// <param name="max">最多收几张（= <c>UploadService.MAX_THUMBS</c> 的剩余额度）。</param>
        public static void BeginPick(string initialDir, int max)
        {
            lock (s_Gate)
            {
                if (s_Busy) return;
                s_Busy = true;
                s_HasResult = false;
                s_Result = null;
            }
            try
            {
                Thread t = new Thread(PickThread);
                t.IsBackground = true;                    // 退出时不拦进程（安全红线第 7 条）
                t.SetApartmentState(ApartmentState.STA);  // 这一句就是 0.10.0 缺的那块
                t.Name = "BlueprintHub.FileDialog";
                t.Start(new object[] { initialDir ?? string.Empty, max });
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("BeginPick: " + ex.GetType().Name + " " + ex.Message);
                Deliver(null, string.Empty);
            }
        }

        static void PickThread(object arg)
        {
            object[] a = (object[])arg;
            string initialDir = (string)a[0];
            int max = (int)a[1];
            string used = string.Empty;
            string[] files = null;
            try { files = PickOnSta(initialDir, max, out used); }
            catch (Exception ex)
            {
                // 拿不到对话框不是世界的末日：表单还在，玩家选的图还在，只是这一次没加进去。
                BlueprintHubMod.log.Warn("选择文件: " + ex.GetType().Name + " " + ex.Message);
                files = null;
            }
            Deliver(files, used);
        }

        /// <summary>把结果交回槽位（后台线程调；主线程在 TakeResult 里一次性取走）。</summary>
        private static void Deliver(string[] files, string usedDir)
        {
            lock (s_Gate)
            {
                s_Result = files;
                s_HasResult = true;
                s_Busy = false;
                if (files != null && files.Length > 0 && !string.IsNullOrEmpty(usedDir)) s_UsedDir = usedDir;
            }
        }

        /// <summary>
        /// 主线程取走这一次的结果（取完即清）。返回：
        ///  · null = 还没有结果（还在弹）；
        ///  · 空数组 = 玩家取消或什么都没选；
        ///  · 非空数组 = 已按白名单+去重+封顶收口的路径。
        /// </summary>
        public static string[] TakeResult()
        {
            lock (s_Gate)
            {
                if (!s_HasResult) return null;
                s_HasResult = false;
                return s_Result;
            }
        }

        /// <summary>取消时把槽位清掉（面板都关了，不该还留一条「待取」的结果在下次开机时冒出来）。</summary>
        public static void AbandonPending()
        {
            lock (s_Gate)
            {
                s_HasResult = false;
                s_Result = null;
            }
        }

        /// <summary>
        /// STA 线程上的本体。返回 null = 失败/取消。
        ///
        /// v0.12.0 需求 5：**先走真正的资源管理器对话框**（<see cref="ExplorerDialog"/>，Vista 起的
        /// IFileDialog），它画出来才是带左侧「此电脑」导航栏、地址栏、搜索框的那一套；
        /// 只有在它整条路不可用时才退回下面这个 WinForms 版本 ——
        /// 本机游戏目录里那份 System.Windows.Forms 是 Mono 版，它画的是 Vista 之前的**老式小窗口**
        /// （作者实机看到的就是那个，原话「你打开的不知道是什么玩意」）。
        /// 退路留着是为了「一颗点了什么都没发生的按钮」永远不出现：旧窗口丑，但能选文件。
        /// </summary>
        private static string[] PickOnSta(string initialDir, int max, out string usedDir)
        {
            // ---- 首选：资源管理器式对话框 ----
            try
            {
                string used;
                string[] got = ExplorerDialog.Show(initialDir, FILTER_NAME, FILTER_SPEC, max, out used);
                if (got != null)
                {
                    usedDir = used;
                    return got;     // 空数组 = 玩家取消，这也是有效结果，不要再退回去弹第二个窗口
                }
                // null = 这条路整个不可用 → 往下走 WinForms
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("资源管理器对话框不可用，退回旧式：" + ex.GetType().Name);
            }

            // ---- 退路：WinForms 那份（Mono 版画的是老式窗口，但能选文件）----
            usedDir = string.Empty;
            using (var dlg = new System.Windows.Forms.OpenFileDialog())
            {
                dlg.Multiselect = true;                 // 需求原话：一次多张
                dlg.Filter = FILTER_IMAGES;
                dlg.CheckFileExists = true;
                dlg.CheckPathExists = true;
                dlg.RestoreDirectory = true;            // 不改游戏 CWD（见类注释第二条）
                dlg.AddExtension = false;               // 我们不写新文件，不该替玩家补扩展名
                dlg.Title = string.Empty;               // 留空 = Windows 自己的「打开 / Open」，按玩家的系统语言
                try
                {
                    if (!string.IsNullOrEmpty(initialDir) && Directory.Exists(initialDir))
                    {
                        dlg.InitialDirectory = initialDir;
                        usedDir = initialDir;
                    }
                }
                catch (Exception) { /* 起始目录读不到不影响选文件，交给 Windows 自己记的上一处 */ }

                // ShowDialog() 不传 owner：这条线程没有游戏窗口可挂，传了反而会把对话框甩到别的显示器上。
                // 它照样是模态的（对这条线程自己），游戏主线程不受影响 —— 这正是挪出主线程要的效果。
                System.Windows.Forms.DialogResult r = dlg.ShowDialog();
                if (r != System.Windows.Forms.DialogResult.OK) return null;   // 取消：什么都不做
                string[] names = dlg.FileNames;
                if (names == null || names.Length == 0) return new string[0];

                // 玩家真正去到的目录：以他选的第一张文件所在目录为准（他可能从别处选的）
                try
                {
                    string dir = Path.GetDirectoryName(names[0]);
                    if (!string.IsNullOrEmpty(dir)) usedDir = dir;
                }
                catch (Exception) { }

                string[] accepted = ShotPickKit.Accept(names, max);
                int dropped = names.Length - accepted.Length;
                if (dropped > 0)
                {
                    // 只写日志不上界面：界面上那一行由调用方按「已收到几张 / 上限几张」说，
                    // 而「哪些被丢了、为什么」属于排障信息（《CS2 Mod Dev》硬规则 20：不给玩家做括号解释）
                    BlueprintHubMod.log.Info("选择文件：" + names.Length + " 个里收 " + accepted.Length
                        + " 个（丢 " + dropped + "：非图片/重复/超上限）");
                }
                return accepted;
            }
        }

        /// <summary>
        /// 挑选封面/截图时默认打开的目录（v0.13.0 需求 5）。
        ///
        /// 作者原话：「封面和截图选择按钮的文件夹路径改为都市天际线2的默认拍照保存的路径（适配每个玩家电脑）。」
        /// 上一版的顺序是先看 <c>我的图片\Screenshots</c>（Windows 自己按 PrintScreen 的地方），
        /// 游戏里拍的照片在**另一个**目录 —— 于是玩家点开对话框看到的是别的图。
        ///
        /// 天际线2 的照片落在 Unity 的 <c>persistentDataPath/Screenshots</c>：
        /// 在 Windows 上就是 <c>%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Screenshots</c>
        /// （本机实测存在，见 2026-10 的列目录记录）。用 <c>Application.persistentDataPath</c> 而不是拼死路径，
        /// 换机器/换盘符/非中文系统都自动跟着走 —— 这就是「适配每个玩家电脑」的做法。
        ///
        /// 顺序：
        ///  ① 游戏的 <c>Screenshots</c>（作者点名的那一个）；
        ///  ② <c>我的图片\Screenshots</c>（Windows 截图；玩家没有游戏内照片时通常在这里）；
        ///  ③ <c>persistentDataPath</c> 本身（一定存在）；
        ///  ④ 空串 = 交给 Windows 自己记的上一次位置。
        /// </summary>
        public static string PlayerScreenshotsDir()
        {
            try
            {
                string game = Path.Combine(UnityEngine.Application.persistentDataPath, "Screenshots");
                if (Directory.Exists(game)) return game;
            }
            catch (Exception) { }
            try
            {
                string pic = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
                if (!string.IsNullOrEmpty(pic) && Directory.Exists(pic)) return pic;
            }
            catch (Exception) { }
            try { return UnityEngine.Application.persistentDataPath; }
            catch (Exception) { return string.Empty; }
        }
    }
}
