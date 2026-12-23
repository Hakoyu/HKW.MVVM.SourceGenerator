namespace HKW.MVVM.SourceGenerator.Fody;

/// <summary>
/// 模块编织器日志封装
/// </summary>
internal class ModuleWeaverLogger(ModuleWeaver moduleWeaver, bool noInfo = false)
{
    private readonly Action<string> _logInfo = moduleWeaver.WriteInfo;
    private readonly Action<string> _logWarning = moduleWeaver.WriteWarning;
    private readonly Action<string> _logError = moduleWeaver.WriteError;
    private readonly bool _noInfo = noInfo;

    public void LogInfo(string message)
    {
        try
        {
            if (_noInfo)
                _logWarning?.Invoke(message);
            else
                _logInfo?.Invoke(message);
        }
        catch { }
    }

    public void LogWarning(string message)
    {
        _logWarning?.Invoke(message);
    }

    public void LogError(string message)
    {
        _logError?.Invoke(message);
    }
}
