using System.Runtime.InteropServices;

namespace MeslyPdfReader.App.Shell;

/// <summary>
/// Simple MAPI ile kullanıcının varsayılan e-posta programında ekli yeni ileti açar (Outlook, Thunderbird…).
/// İleti gönderilmez; kullanıcı kendisi gönderir. MEBB Pdf Reader hiçbir sunucuya bağlanmaz.
/// </summary>
public static class Mapi
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private sealed class MapiMessageW
    {
        public int Reserved;
        public string? Subject;
        public string? NoteText;
        public string? MessageType;
        public string? DateReceived;
        public string? ConversationId;
        public int Flags;
        public IntPtr Originator;
        public int RecipCount;
        public IntPtr Recips;
        public int FileCount;
        public IntPtr Files;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MapiFileDescW
    {
        public int Reserved;
        public int Flags;
        public int Position;
        public IntPtr PathName;
        public IntPtr FileName;
        public IntPtr FileType;
    }

    [DllImport("mapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "MAPISendMailW")]
    private static extern int MAPISendMailW(IntPtr session, IntPtr uiParam, MapiMessageW message, int flags, int reserved);

    private const int MapiLogonUi = 0x1, MapiDialog = 0x8, MapiDialogModeless = 0xC;
    private const int SuccessSuccess = 0, UserAbort = 1;

    /// <returns>null: başarılı ya da kullanıcı vazgeçti; değilse hata iletisi.</returns>
    public static string? Compose(IntPtr owner, string subject, IReadOnlyList<string> attachments)
    {
        int size = Marshal.SizeOf<MapiFileDescW>();
        var files = Marshal.AllocHGlobal(size * attachments.Count);
        var strings = new List<IntPtr>();
        try
        {
            for (int i = 0; i < attachments.Count; i++)
            {
                var path = Marshal.StringToHGlobalUni(attachments[i]);
                var name = Marshal.StringToHGlobalUni(System.IO.Path.GetFileName(attachments[i]));
                strings.Add(path); strings.Add(name);
                Marshal.StructureToPtr(new MapiFileDescW { Position = -1, PathName = path, FileName = name }, files + i * size, false);
            }
            var msg = new MapiMessageW { Subject = subject, NoteText = "", FileCount = attachments.Count, Files = files };
            int rc = MAPISendMailW(IntPtr.Zero, owner, msg, MapiLogonUi | MapiDialog, 0);
            return rc is SuccessSuccess or UserAbort ? null : rc switch
            {
                2 or 3 => "Varsayılan e-posta programı bulunamadı ya da yanıt vermedi. Windows Ayarları → Uygulamalar → Varsayılan uygulamalar'dan bir e-posta programı seçin.",
                _ => $"E-posta programı iletiyi açamadı (MAPI hata kodu {rc}).",
            };
        }
        catch (DllNotFoundException) { return "Bu bilgisayarda e-posta (MAPI) desteği yok. Dosyayı kaydedip e-postanıza elle ekleyin."; }
        catch (EntryPointNotFoundException) { return "Bu bilgisayarda e-posta (MAPI) desteği yok. Dosyayı kaydedip e-postanıza elle ekleyin."; }
        finally
        {
            foreach (var s in strings) Marshal.FreeHGlobal(s);
            Marshal.FreeHGlobal(files);
        }
    }
}
