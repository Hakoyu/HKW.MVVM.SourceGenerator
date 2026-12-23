using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.MVVM.SourceGenerator;

internal enum DIGraphLifetime
{
    Transient,
    Scoped,
    Singleton,
}

/// <summary>
/// DI 配置类增量值模型 (不含任何 Roslyn 对象)
/// </summary>
internal sealed record DIConfigurationModel(
    string SymbolKey,
    string HintName,
    string? Namespace,
    string Name,
    string Accessibility,
    bool IsValid,
    bool StrictValidation,
    DiagnosticInfo? InvalidDiagnostic
);

/// <summary>
/// DI 依赖描述值模型
/// </summary>
internal readonly record struct DIDependencyModel(
    string TypeKey,
    string TypeDisplayName,
    string TypeGlobalFullName,
    bool IsEnumerable,
    bool IsBuiltIn
);

/// <summary>
/// 单条 DI 服务注册的增量值模型 (含工厂表达式, 依赖元数据与位置诊断信息)
/// </summary>
internal sealed record DIRegistrationModel(
    string ContainingTypeKey,
    string ServiceTypeKey,
    string ServiceTypeName,
    string ServiceTypeFullName,
    string ServiceTypeGlobalFullName,
    string ImplementationTypeKey,
    string ImplementationTypeName,
    string ImplementationTypeGlobalFullName,
    string MethodName,
    bool IsServiceMapping,
    DIGraphLifetime Lifetime,
    string SourceFilePath,
    int SourceSpanStart,
    DiagnosticLocationInfo LocationAnchor,
    bool IsConstructible,
    string? FactoryExpression,
    EquatableArray<string> MethodInvocations,
    EquatableArray<DIDependencyModel> Dependencies,
    DiagnosticInfo? FactoryDiagnostic
)
{
    /// <summary>
    /// 在当前注册源码位置上创建指定诊断
    /// </summary>
    public DiagnosticInfo CreateDiagnosticAtLocation(
        DiagnosticDescriptor descriptor,
        params string[] messageArgs
    )
    {
        return LocationAnchor.CreateDiagnostic(descriptor, messageArgs);
    }
}

/// <summary>
/// 单次调用扫描产出的注册集合与诊断集合
/// </summary>
internal sealed record DIRegistrationScanModel(
    EquatableArray<DIRegistrationModel> Registrations,
    EquatableArray<(string ContainingTypeKey, string ServiceTypeKey)> ManualServiceKeys,
    EquatableArray<DiagnosticInfo> Diagnostics
)
{
    public static DIRegistrationScanModel Empty { get; } =
        new(
            EquatableArray<DIRegistrationModel>.Empty,
            EquatableArray<(string, string)>.Empty,
            EquatableArray<DiagnosticInfo>.Empty
        );

    public bool IsEmpty =>
        Registrations.IsEmpty && ManualServiceKeys.IsEmpty && Diagnostics.IsEmpty;
}

/// <summary>
/// DI 生成器最终输出聚合模型 (按配置类归并去重并完成依赖图分析)
/// </summary>
internal sealed record DIConfigurationOutputModel(
    DIConfigurationModel Configuration,
    EquatableArray<DIRegistrationModel> Registrations,
    EquatableArray<DiagnosticInfo> Diagnostics
);
