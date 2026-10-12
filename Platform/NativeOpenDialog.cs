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
    /// 三条纪律：
    ///  · **只在主线程调**（STA）。WinForms 在非 STA 线程上会抛，这里先判一次并写日志，别让它变成一条看不懂的异常。
    ///  · **不改变游戏进程的工作目录**：<c>RestoreDirectory = true</c>。
    ///    默认值是 false，即选完文件把进程 CWD 留在玩家打开的那个文件夹 —— 那会改变游戏里所有相对路径的解析，
    ///    属于「我们没写存档却动了进程全局状态」那一类，绝不允许。
    ///  · **任何失败都只回一句提示**：取消、异常、拿不到名字，一律返回 null/空，由调用方给 <c>SHOT_FAIL</c>，
    ///    表单其余部分维持原样（这条与 0.9.0 那一路的兜底口径一致）。
    ///
    /// <b>实机才能验的一条</b>（v0.10.0 计划里唯一的未验证项）：零售版里这个对话框能不能正常显示、
    /// 多选取回几份、被游戏窗口挡住没有。失败兜底已经写好 —— 退回来就是「SHOT_FAIL 一句 + 日志一行」，
    /// 不会崩、不会吞掉已经填好的字段。
    /// </summary>
    public static class NativeOpenDialog
    {
        /// <summary>文件类型那一栏的字面：**只写格式名，不写句子**（PNG / JPEG 是术语词，任何语言的 Windows 都这么叫）。</summary>
        private const string FILTER_IMAGES = "PNG / JPEG (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg";

        /// <summary>
        /// 弹一次资源管理器，返回玩家选中的图片路径（已按白名单+去重+封顶收口）。
        /// 空数组 = 什么都没选到；null = 对话框失败/取消（调用方两种情况给同一句提示）。
        /// </summary>
        /// <param name="initialDir">起始目录：Photo Mode 落盘处优先。不存在就交给 Windows 自己记的上一处。</param>
        /// <param name="max">最多收几张（= <c>UploadService.MAX_THUMBS</c>）。</param>
        public static string[] PickImages(string initialDir, int max)
        {
            try
            {
                // 主线程之外一律不弹：WinForms 的对话框消息循环必须挂在 STA 线程上。
                // 这条判据同时挡掉「以后有人在后台线程里顺手调这个方法」——那会直接抛进我们的 catch，
                // 玩家看到的就是一颗永远按不动的按钮。
                if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                {
                    BlueprintHubMod.log.Warn("选择文件：调用线程不是 STA，已拒绝（这条必须在主线程走）");
                    return null;
                }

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
                            dlg.InitialDirectory = initialDir;
                    }
                    catch (Exception) { /* 起始目录读不到不影响选文件，交给 Windows 自己记的上一处 */ }

                    System.Windows.Forms.DialogResult r = dlg.ShowDialog();
                    if (r != System.Windows.Forms.DialogResult.OK) return null;   // 取消：什么都不做
                    string[] names = dlg.FileNames;
                    if (names == null || names.Length == 0) return new string[0];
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
            catch (Exception ex)
            {
                // 拿不到对话框不是世界的末日：表单还在，玩家选的图还在，只是这一次没加进去。
                BlueprintHubMod.log.Warn("选择文件: " + ex.GetType().Name + " " + ex.Message);
                return null;
            }
        }
    }
}
