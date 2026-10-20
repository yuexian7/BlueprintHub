using System;
using System.IO;
using System.Runtime.InteropServices;

namespace BlueprintHub.Platform
{
    /// <summary>
    /// v0.12.0 需求 5：**真正的** Windows 资源管理器「打开文件」对话框。
    ///
    /// 作者原话：「截图和封面打开的是 Windows 的文件资源管理器啊，就是『此电脑』，
    /// 弹出来就默认是屏幕截图的目录，你打开的不知道是什么玩意。」
    ///
    /// 上一版用的是 <c>System.Windows.Forms.OpenFileDialog</c>，为什么它画出来是**老式小窗口**：
    /// 本机游戏目录里那份 <c>Cities2_Data\Managed\System.Windows.Forms.dll</c> 是 **Unity/Mono 版**的
    /// （不是微软桌面版）—— Mono 的 OpenFileDialog 实现直接调 <c>comdlg32!GetOpenFileNameW</c>，
    /// 而那个 API 画的就是 Vista 之前的老式对话框（没有左边导航栏、没有「此电脑」、没有地址栏）。
    /// 微软桌面版靠 <c>FileDialog.AutoUpgradeEnabled</c> 在 Vista+ 上改用 IFileDialog，
    /// **Mono 那份压根不认这个开关**（它不是微软的实现），所以这个属性怎么写都没用。
    ///
    /// 所以这里绕开 WinForms，直接走 Vista 起的 COM 接口 <c>IFileOpenDialog</c>
    /// （CLSID_FileOpenDialog）：它由 shell32 提供，画出来的**就是资源管理器那一套**
    /// （左侧导航栏含「此电脑」、地址栏、搜索框、视图按钮，标题与按钮按玩家的系统语言）。
    ///
    /// 为什么不 P/Invoke <c>GetOpenFileNameW</c> 的结构体：那个 <c>OPENFILENAME</c> 字段顺序/对齐
    /// 记不准，写错就是内存破坏（游戏随机崩），撞在《CS2 Mod Safety》第 1 条上。
    /// COM 接口不一样：下面这些 <c>[ComImport]</c> 声明只写**虚表顺序与签名**，
    /// 由运行时按 vtable 派发，没有任何手写结构体布局 —— 顺序错了是「调用失败回一句提示」，
    /// 不会变成内存破坏。这也是全项目唯一一处 COM 互操作，集中在这一个文件里。
    ///
    /// 三条纪律（与旧实现一致，逐条保留）：
    ///  · 起始目录用 <c>SetFolder</c>（而不是 SetDefaultFolder）：作者要的是「弹出来就在截图目录」，
    ///    后者只是「默认位置」，会被 Windows 记着的上次位置盖掉。
    ///  · 任何失败只回 null，由调用方给一句提示，表单其余部分维持原样；
    ///    **COM 这条路失败就退回 WinForms 那个老式对话框** —— 一颗点了什么都没发生的按钮比丑窗口更糟。
    ///  · 只在这条**自建的 STA 线程**上调用（COM 单线程套间要求，见 NativeOpenDialog.BeginPick）。
    /// </summary>
    internal static class ExplorerDialog
    {
        // ---- 选项位（shobjidl.h 的 FILEOPENDIALOGOPTIONS）----
        private const uint FOS_NOCHANGEDIR = 0x00000008;      // 不改变进程 CWD（与旧实现的 RestoreDirectory 同义）
        private const uint FOS_FORCEFILESYSTEM = 0x00000040;  // 只让玩家选真实文件系统里的东西（云占位除外）
        private const uint FOS_ALLOWMULTISELECT = 0x00000200; // 需求：一次多张
        private const uint FOS_PATHMUSTEXIST = 0x00000800;
        private const uint FOS_FILEMUSTEXIST = 0x00001000;

        // ---- GetDisplayName 的显示形态：要的是「文件系统全路径」----
        private const uint SIGDN_FILESYSPATH = 0x80058000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct COMDLG_FILTERSPEC
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string pszName;
            [MarshalAs(UnmanagedType.LPWStr)] public string pszSpec;
        }

        // ---------------- COM 接口（只声明虚表顺序，不碰内存布局）----------------

        [ComImport, Guid("b4db1657-70d7-485e-8e3e-6fcb5a5c1802"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IModalWindow
        {
            [PreserveSig] int Show(IntPtr parent);              // 0 = OK，1 = 取消，2 = 其它错误
        }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog : IModalWindow
        {
            // 注意：下面这些**必须**按虚表顺序全写出来（哪怕用不到），少写一个后面全体错位。
            [PreserveSig] int SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            [PreserveSig] int SetFileTypeIndex(uint iFileType);
            [PreserveSig] int GetFileTypeIndex(out uint piFileType);
            [PreserveSig] int Advise(IntPtr pfde, out uint pdwCookie);
            [PreserveSig] int Unadvise(uint dwCookie);
            [PreserveSig] int SetOptions(uint fos);
            [PreserveSig] int GetOptions(out uint pfos);
            [PreserveSig] int SetDefaultFolder(IShellItem psi);
            [PreserveSig] int SetFolder(IShellItem psi);
            [PreserveSig] int GetFolder(out IShellItem ppsi);
            [PreserveSig] int GetCurrentSelection(out IShellItem ppsi);
            [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            [PreserveSig] int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            [PreserveSig] int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            [PreserveSig] int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            [PreserveSig] int GetResult(out IShellItem ppsi);
            [PreserveSig] int AddPlace(IShellItem psi, uint fdap);
            [PreserveSig] int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            [PreserveSig] int Close(int hr);
            [PreserveSig] int SetClientGuid(ref Guid guid);
            [PreserveSig] int ClearClientData();
            [PreserveSig] int SetFilter(IntPtr pFilter);
        }

        [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog : IFileDialog
        {
            // 继承 IFileDialog 的全部虚表槽位必须在派生接口里**再写一遍**（C# 的 COM 互操作约定）
            [PreserveSig] new int Show(IntPtr parent);
            [PreserveSig] new int SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            [PreserveSig] new int SetFileTypeIndex(uint iFileType);
            [PreserveSig] new int GetFileTypeIndex(out uint piFileType);
            [PreserveSig] new int Advise(IntPtr pfde, out uint pdwCookie);
            [PreserveSig] new int Unadvise(uint dwCookie);
            [PreserveSig] new int SetOptions(uint fos);
            [PreserveSig] new int GetOptions(out uint pfos);
            [PreserveSig] new int SetDefaultFolder(IShellItem psi);
            [PreserveSig] new int SetFolder(IShellItem psi);
            [PreserveSig] new int GetFolder(out IShellItem ppsi);
            [PreserveSig] new int GetCurrentSelection(out IShellItem ppsi);
            [PreserveSig] new int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            [PreserveSig] new int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            [PreserveSig] new int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            [PreserveSig] new int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            [PreserveSig] new int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            [PreserveSig] new int GetResult(out IShellItem ppsi);
            [PreserveSig] new int AddPlace(IShellItem psi, uint fdap);
            [PreserveSig] new int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            [PreserveSig] new int Close(int hr);
            [PreserveSig] new int SetClientGuid(ref Guid guid);
            [PreserveSig] new int ClearClientData();
            [PreserveSig] new int SetFilter(IntPtr pFilter);
            // IFileOpenDialog 自己的两个
            [PreserveSig] int GetResults(out IShellItemArray ppenum);
            [PreserveSig] int GetSelectedItems(out IShellItemArray ppsai);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetParent(out IShellItem ppsi);
            [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
            [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemArray
        {
            [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetPropertyStore(uint flags, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetPropertyDescriptionList(IntPtr keyType, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetAttributes(uint attribFlags, uint sfgaoMask, out uint psfgaoAttribs);
            [PreserveSig] int GetCount(out uint pdwNumItems);
            [PreserveSig] int GetItemAt(uint dwIndex, out IShellItem ppsi);
            [PreserveSig] int EnumItems(out IntPtr ppenumShellItems);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);

        private static readonly Guid IID_IShellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");

        /// <summary>
        /// 弹一次资源管理器式「打开文件」，返回玩家选中的路径（已过白名单/去重/封顶）。
        /// 取消 = 空数组；这条 COM 路整个不可用 = null（调用方退回 WinForms 那个老式对话框）。
        /// </summary>
        /// <param name="initialDir">起始目录（玩家截图夹或他上次用过的目录）</param>
        /// <param name="filterName">文件类型那一栏的名字（只写格式名，不写句子）</param>
        /// <param name="filterSpec">通配符，如 <c>*.png;*.jpg</c></param>
        /// <param name="max">最多收几张</param>
        /// <param name="usedDir">实际打开在的目录（下一次从这里开）</param>
        public static string[] Show(string initialDir, string filterName, string filterSpec, int max, out string usedDir)
        {
            usedDir = string.Empty;
            IFileOpenDialog dlg = null;
            try
            {
                dlg = (IFileOpenDialog)new FileOpenDialogCoClass();

                uint opts;
                if (dlg.GetOptions(out opts) == 0)
                {
                    opts |= FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_FILEMUSTEXIST | FOS_NOCHANGEDIR;
                    if (max > 1) opts |= FOS_ALLOWMULTISELECT;     // 挑封面时是单选，别给一个会让人误会的多选框
                    dlg.SetOptions(opts);
                }

                // 文件类型：只留图片。两段式（名字 | 通配符）由 shell 画成下拉里那一行。
                COMDLG_FILTERSPEC spec;
                spec.pszName = filterName;
                spec.pszSpec = filterSpec;
                IntPtr specBuf = Marshal.AllocCoTaskMem(Marshal.SizeOf(typeof(COMDLG_FILTERSPEC)));
                try
                {
                    Marshal.StructureToPtr(spec, specBuf, false);
                    dlg.SetFileTypes(1, specBuf);
                }
                finally { Marshal.FreeCoTaskMem(specBuf); }

                dlg.SetDefaultExtension(string.Empty);   // 我们不写新文件，不替玩家补扩展名
                dlg.SetFileName(string.Empty);
                dlg.SetTitle(string.Empty);              // 留空 = shell 自己的「打开 / Open」，按玩家系统语言

                // 起始目录：SetFolder（不是 SetDefaultFolder，理由见类注释第一条）
                if (!string.IsNullOrEmpty(initialDir) && Directory.Exists(initialDir))
                {
                    IShellItem folder = null;
                    try
                    {
                        object o;
                        Guid iid = IID_IShellItem;
                        SHCreateItemFromParsingName(initialDir, IntPtr.Zero, ref iid, out o);
                        folder = (IShellItem)o;
                        if (folder != null)
                        {
                            dlg.SetFolder(folder);
                            usedDir = initialDir;
                        }
                    }
                    catch (Exception ex)
                    {
                        // 起始目录读不到不影响选文件：shell 会退回它自己记着的上一个位置
                        BlueprintHubMod.log.Info("起始目录设置失败（不影响选文件）：" + ex.GetType().Name);
                    }
                    finally { if (folder != null) Marshal.ReleaseComObject(folder); }
                }

                // Show(IntPtr.Zero)：这条线程没有游戏窗口可挂（见 NativeOpenDialog 的注释）
                int hr = dlg.Show(IntPtr.Zero);
                if (hr != 0) return new string[0];       // 1/2 = 取消或失败，都当「这次没选」

                IShellItemArray arr;
                if (dlg.GetResults(out arr) != 0 || arr == null) return new string[0];
                try
                {
                    uint count;
                    if (arr.GetCount(out count) != 0 || count == 0) return new string[0];
                    string[] names = new string[count];
                    int got = 0;
                    for (uint i = 0; i < count; i++)
                    {
                        IShellItem item;
                        if (arr.GetItemAt(i, out item) != 0 || item == null) continue;
                        IntPtr psz = IntPtr.Zero;
                        try
                        {
                            if (item.GetDisplayName(SIGDN_FILESYSPATH, out psz) != 0 || psz == IntPtr.Zero) continue;
                            string path = Marshal.PtrToStringUni(psz);
                            if (!string.IsNullOrEmpty(path)) names[got++] = path;
                        }
                        finally
                        {
                            if (psz != IntPtr.Zero) Marshal.FreeCoTaskMem(psz);
                            Marshal.ReleaseComObject(item);
                        }
                    }
                    if (got == 0) return new string[0];

                    // 玩家真正去到的目录：以他选的第一张所在目录为准（他可能从别处选的）
                    try
                    {
                        string dir = Path.GetDirectoryName(names[0]);
                        if (!string.IsNullOrEmpty(dir)) usedDir = dir;
                    }
                    catch (Exception) { }

                    string[] accepted = Bpc.ShotPickKit.Accept(names, max);
                    int dropped = got - accepted.Length;
                    if (dropped > 0)
                    {
                        BlueprintHubMod.log.Info("选择文件：" + got + " 个里收 " + accepted.Length
                            + " 个（丢 " + dropped + "：非图片/重复/超上限）");
                    }
                    return accepted;
                }
                finally { Marshal.ReleaseComObject(arr); }
            }
            catch (Exception ex)
            {
                // 这条路整体不可用（系统太老 / COM 注册有问题 / 套间不对）→ 交回调用方退回 WinForms
                BlueprintHubMod.log.Warn("ExplorerDialog: " + ex.GetType().Name + " " + ex.Message);
                return null;
            }
            finally
            {
                if (dlg != null) { try { Marshal.ReleaseComObject(dlg); } catch (Exception) { } }
            }
        }

        /// <summary>
        /// CLSID_FileOpenDialog 的 coclass。C# 里要一个能 <c>new</c> 的类型才能激活 COM 对象，
        /// 所以声明成空的 ComImport 类（不需要任何成员，接口从 IFileOpenDialog 转过去）。
        /// </summary>
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogCoClass
        {
        }
    }
}
