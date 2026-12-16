using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CodexToolsHost.UI
{
    // One filesystem item at a time. Shell recycle only; no permanent-delete fallback.
    internal static class InkRecycle
    {
        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr ctx, ref Guid handler, ref Guid iid,
                [MarshalAs(UnmanagedType.Interface)] out ITransferSource source);
        }
        [ComImport, Guid("00ADB003-BDE9-45C6-8E29-D09F9353E108"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITransferSource
        {
            void Advise(); void Unadvise(); void SetProperties(); void OpenItem(); void MoveItem();
            [PreserveSig] int RecycleItem(IShellItem file, IShellItem dest, uint flags, out IShellItem moved);
        }
        [DllImport("shell32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr ctx, ref Guid iid, out IShellItem item);
        [DllImport("shell32.dll", ExactSpelling=true)]
        private static extern int SHGetKnownFolderItem(ref Guid folder, uint flags, IntPtr token, ref Guid iid, out IShellItem item);

        internal static byte Kind(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".txt": case ".md": case ".pdf": case ".doc": case ".docx": return 1;
                case ".jpg": case ".jpeg": case ".png": case ".gif": case ".bmp": return 2;
                case ".xls": case ".xlsx": case ".csv": return 4;
                case ".c": case ".py": case ".cs": case ".cpp": case ".m": case ".h": return 5;
                default: return 3;
            }
        }

        internal static FileInfo Candidate(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || path.Length >= 260 || path.Length < 4 ||
                path[1] != ':' || path[2] != '\\' || path.IndexOf(':',2)>=0 ||
                path.IndexOfAny(new[]{'\r','\n','\u202e','\u202d'})>=0) return null;
            var file = new FileInfo(path);
            if (!String.Equals(path,file.FullName,StringComparison.OrdinalIgnoreCase) ||
                new DriveInfo(Path.GetPathRoot(path)).DriveType != DriveType.Fixed ||
                !file.Exists || file.Length > 256L*1024*1024 ||
                (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline |
                FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly)) != 0) return null;
            foreach (string root in new[]{Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetEnvironmentVariable("OneDrive"),Environment.GetEnvironmentVariable("OneDriveConsumer"),
                Environment.GetEnvironmentVariable("OneDriveCommercial")})
                if (!String.IsNullOrWhiteSpace(root) && path.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)) return null;
            for(var p=file.Directory;p!=null && p.Parent!=null;p=p.Parent)
                if ((p.Attributes & (FileAttributes.ReparsePoint|FileAttributes.System))!=0 ||
                    p.Name.StartsWith("OneDrive",StringComparison.OrdinalIgnoreCase) ||
                    p.Name.Equals("$Recycle.Bin",StringComparison.OrdinalIgnoreCase)) return null;
            return file;
        }
        internal static bool Recycle(FileInfo original)
        {
            var f=Candidate(original.FullName);
            if(f==null || f.LastWriteTimeUtc!=original.LastWriteTimeUtc || f.Length!=original.Length ||
               f.CreationTimeUtc!=original.CreationTimeUtc) return false;
            Guid shell=typeof(IShellItem).GUID, source=typeof(ITransferSource).GUID;
            Guid handler=new Guid("D5E346A1-F753-4932-B403-4574800E2498");
            Guid folder=new Guid("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");
            IShellItem parent=null,item=null,bin=null,moved=null;
            ITransferSource transfer=null;
            try
            {
                if(SHCreateItemFromParsingName(f.FullName,IntPtr.Zero,ref shell,out item)!=0 ||
                   SHCreateItemFromParsingName(f.DirectoryName,IntPtr.Zero,ref shell,out parent)!=0 ||
                   SHGetKnownFolderItem(ref folder,0,IntPtr.Zero,ref shell,out bin)!=0 ||
                   parent.BindToHandler(IntPtr.Zero,ref handler,ref source,out transfer)!=0)return false;
                return transfer.RecycleItem(item,bin,0,out moved)>=0 && moved!=null && !File.Exists(f.FullName);
            }
            finally
            {
                foreach(object obj in new object[]{moved,transfer,bin,item,parent})
                    if(obj!=null) Marshal.ReleaseComObject(obj);
            }
        }
    }
}
