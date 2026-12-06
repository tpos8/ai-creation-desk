using System.Runtime.InteropServices;

namespace WorkflowDesk;

internal static class ModelRecycle
{
    private const uint RecycleOnDelete=0x00080000;
    private const uint Silent=0x0004,NoConfirmation=0x0010,AllowUndo=0x0040,NoErrorUi=0x0400;

    public static void Send(string path,nint owner)
    {
        var iid=new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        Marshal.ThrowExceptionForHR(FromPath(path,IntPtr.Zero,ref iid,out var item));
        try
        {
            var operation=(IFileOperation)new FileOperation();
            try
            {
                operation.SetOwnerWindow(owner);
                operation.SetOperationFlags(RecycleOnDelete|Silent|NoConfirmation|AllowUndo|NoErrorUi);
                operation.DeleteItem(item,IntPtr.Zero);
                operation.PerformOperations();
                operation.GetAnyOperationsAborted(out var aborted);
                if(aborted)throw new IOException("Windows 未完成回收操作。请检查文件是否正在使用，以及驱动器的回收站设置。");
            }
            finally {Marshal.ReleaseComObject(operation);}
        }
        catch(COMException ex)
        {
            throw new IOException("Windows 无法将模型移入回收站。请检查文件占用或磁盘状态。",ex);
        }
        finally {Marshal.Release(item);}
    }

    [DllImport("Shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,EntryPoint="SHCreateItemFromParsingName")]
    private static extern int FromPath(string path,nint context,ref Guid iid,out nint item);

    [ComImport,Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
    private class FileOperation;

    [ComImport,Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(nint sink,out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(nint message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint owner);
        void ApplyPropertiesToItem(nint item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(nint item,nint name,nint sink);
        void RenameItems(nint items,nint name);
        void MoveItem(nint item,nint folder,nint name,nint sink);
        void MoveItems(nint items,nint folder);
        void CopyItem(nint item,nint folder,nint name,nint sink);
        void CopyItems(nint items,nint folder);
        void DeleteItem(nint item,nint sink);
        void DeleteItems(nint items);
        void NewItem(nint folder,uint attributes,nint name,nint template,nint sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)]out bool aborted);
    }
}
