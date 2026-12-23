using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator;

internal sealed class RelayCommandInfo
{
    public RelayCommandInfo(
        IMethodSymbol methodSymbol,
        ITypeSymbol? methodReturnType,
        ITypeSymbol? argumentType,
        bool isTask,
        bool hasCancellationToken,
        AttributeInfo attributeInfo
    )
    {
        MethodSymbol = methodSymbol;
        MethodName = methodSymbol.Name;
        MethodReturnType = methodReturnType;
        ArgumentType = argumentType;
        IsTask = isTask;
        HasCancellationToken = hasCancellationToken;
        AttributeInfo = attributeInfo;
    }

    public IMethodSymbol MethodSymbol { get; }
    public string MethodName { get; set; }
    public ITypeSymbol? MethodReturnType { get; set; }
    public ITypeSymbol? ArgumentType { get; set; }
    public bool IsTask { get; set; }
    public bool HasCancellationToken { get; set; }

    /// <summary>
    /// 特性参数字典
    /// </summary>
    public AttributeInfo AttributeInfo { get; set; }
}
