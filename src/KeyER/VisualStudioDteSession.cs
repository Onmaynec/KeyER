using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace KeyER;

// DTE calls run on an STA worker. Store only document identity between calls,
// never a COM proxy tied to a worker apartment that has already exited.
internal sealed class VisualStudioDteSession
{
    private readonly IntPtr _targetHwnd;
    private readonly uint _targetPid;
    private readonly string _documentName;

    private VisualStudioDteSession(IntPtr targetHwnd, uint targetPid, string documentName)
    {
        _targetHwnd = targetHwnd;
        _targetPid = targetPid;
        _documentName = documentName;
    }

    [DllImport("ole32.dll")]
    private static extern int GetRunningObjectTable(uint reserved, out IRunningObjectTable rot);

    [DllImport("ole32.dll")]
    private static extern int CreateBindCtx(uint reserved, out IBindCtx context);

    private static object? FindDte(uint pid)
    {
        if (GetRunningObjectTable(0, out var rot) != 0 ||
            CreateBindCtx(0, out var context) != 0) return null;
        rot.EnumRunning(out var iterator);
        var monikers = new IMoniker[1];
        while (iterator.Next(1, monikers, IntPtr.Zero) == 0)
        {
            var moniker = monikers[0];
            moniker.GetDisplayName(context, null, out var display);
            if (!display.StartsWith("!VisualStudio.DTE.", StringComparison.OrdinalIgnoreCase)) continue;
            var colon = display.LastIndexOf(':');
            if (colon < 0 || !uint.TryParse(display[(colon + 1)..], out var objectPid) || objectPid != pid)
                continue;
            rot.GetObject(moniker, out var value);
            if (value is not null) return value;
        }
        return null;
    }

    internal static bool TryPrepare(IntPtr target, out VisualStudioDteSession? session,
        out string diagnostic)
    {
        session = null;
        var pid = Native.GetWindowProcessId(target);
        if (pid == 0 || !string.Equals(Native.GetWindowProcessName(target),
            "devenv", StringComparison.OrdinalIgnoreCase))
        {
            diagnostic = "Для интеграции Visual Studio выберите окно devenv.exe.";
            return false;
        }
        try
        {
            var value = FindDte(pid);
            if (value is null)
            {
                diagnostic = "Экземпляр DTE активного окна Visual Studio не найден.";
                return false;
            }
            dynamic dte = value;
            dynamic document = dte.ActiveDocument;
            if (document is null)
            {
                diagnostic = "В Visual Studio нет активного текстового документа.";
                return false;
            }
            dynamic textDocument = document.Object("TextDocument");
            string text = textDocument.StartPoint.CreateEditPoint().GetText(textDocument.EndPoint);
            if (text.Length != 0)
            {
                diagnostic = "Проверяемый набор Visual Studio поддерживает только пустой документ.";
                return false;
            }
            string name = document.FullName;
            session = new VisualStudioDteSession(target, pid, name);
            diagnostic = "Visual Studio DTE: пустой редактор подтверждён.";
            return true;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Error("visualstudio-prepare", ex);
            diagnostic = "Не удалось прочитать редактор Visual Studio через DTE: " + ex.GetType().Name;
            return false;
        }
    }

    private bool IsWindowActive() => Native.GetForegroundWindow() == _targetHwnd &&
        Native.GetWindowProcessId(_targetHwnd) == _targetPid;

    private object? FindDocument()
    {
        if (!IsWindowActive()) return null;
        var value = FindDte(_targetPid);
        if (value is null) return null;
        dynamic dte = value;
        dynamic document = dte.ActiveDocument;
        return document is not null && (string)document.FullName == _documentName ? document : null;
    }

    internal bool IsStillActive()
    {
        try { return FindDocument() is not null; }
        catch { return false; }
    }

    internal static Task<T> RunStaAsync<T>(Func<T> operation, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                completion.TrySetResult(operation());
            }
            catch (OperationCanceledException) { completion.TrySetCanceled(token); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    internal (bool matched, bool repaired, string message) Finish(string source,
        CodeIntegrityMode mode, CancellationToken token, Native.TargetSnapshot target)
    {
        token.ThrowIfCancellationRequested();
        if (!Native.MatchesTarget(target))
            return (false, false, "Окно Visual Studio изменилось. Сверка отменена.");
        try
        {
            var value = FindDocument();
            if (value is null)
                return (false, false, "Активный документ Visual Studio изменился. Сверка отменена.");
            dynamic document = value;
            dynamic textDocument = document.Object("TextDocument");
            string original = textDocument.StartPoint.CreateEditPoint().GetText(textDocument.EndPoint);
            token.ThrowIfCancellationRequested();
            var expected = Normalize(source);
            if (Normalize(original) == expected)
                return (true, false, "Visual Studio: итоговый код совпадает с исходником.");
            if (mode != CodeIntegrityMode.VerifyAndRepair)
                return (false, false, "Visual Studio: обнаружено расхождение, исходник не изменён.");

            // Revalidate identity and content immediately before the opt-in edit.
            var current = FindDocument();
            if (current is null || !Native.MatchesTarget(target))
                return (false, false, "Документ Visual Studio изменился. Исправление отменено.");
            dynamic currentDoc = current;
            dynamic currentText = currentDoc.Object("TextDocument");
            if ((string)currentText.StartPoint.CreateEditPoint().GetText(currentText.EndPoint) != original)
                return (false, false, "Содержимое Visual Studio изменилось. Исправление отменено.");
            token.ThrowIfCancellationRequested();
            if (!Native.MatchesTarget(target))
                return (false, false, "Фокус Visual Studio изменился. Исправление отменено.");
            currentText.StartPoint.CreateEditPoint().ReplaceText(currentText.EndPoint, expected, 0);
            string after = currentText.StartPoint.CreateEditPoint().GetText(currentText.EndPoint);
            token.ThrowIfCancellationRequested();
            return Normalize(after) == expected
                ? (true, true, "Visual Studio: расхождения исправлены через DTE.")
                : (false, false, "Visual Studio не подтвердила точное совпадение после исправления.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            DiagnosticLog.Error("visualstudio-complete", ex);
            return (false, false, "Ошибка DTE при проверке Visual Studio: " + ex.GetType().Name);
        }
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
}
