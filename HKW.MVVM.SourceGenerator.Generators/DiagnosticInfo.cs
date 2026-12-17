using System;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace HKW.MVVM.SourceGenerator;

/// <summary>
/// 不持有 Roslyn 对象的不可变诊断值模型, 用于增量管线缓存
/// </summary>
internal readonly record struct DiagnosticInfo(
    DiagnosticDescriptor Descriptor,
    bool HasLocation,
    string FilePath,
    TextSpan TextSpan,
    LinePositionSpan LineSpan,
    EquatableArray<string> MessageArgs,
    bool IsSuppressed,
    EquatableArray<string> SuppressedIds
)
{
    /// <summary>
    /// 使用描述符, 位置与消息参数创建诊断值模型
    /// </summary>
    /// <param name="descriptor">诊断描述符</param>
    /// <param name="location">源码位置</param>
    /// <param name="messageArgs">消息格式化参数</param>
    public static DiagnosticInfo Create(
        DiagnosticDescriptor descriptor,
        Location? location,
        params string[] messageArgs
    )
    {
        var normalizedArgs =
            messageArgs.Length == 0
                ? EquatableArray<string>.Empty
                : new EquatableArray<string>(messageArgs);

        if (location is null || location == Location.None || location.IsInSource is false)
        {
            return new DiagnosticInfo(
                descriptor,
                HasLocation: false,
                FilePath: string.Empty,
                TextSpan: default,
                LineSpan: default,
                MessageArgs: normalizedArgs,
                IsSuppressed: false,
                SuppressedIds: EquatableArray<string>.Empty
            );
        }

        var isSuppressed = IsPragmaSuppressed(location, descriptor.Id);
        var lineSpan = location.GetLineSpan();
        return new DiagnosticInfo(
            descriptor,
            HasLocation: true,
            FilePath: location.SourceTree?.FilePath ?? lineSpan.Path ?? string.Empty,
            TextSpan: location.SourceSpan,
            LineSpan: lineSpan.Span,
            MessageArgs: normalizedArgs,
            IsSuppressed: isSuppressed,
            SuppressedIds: EquatableArray<string>.Empty
        );
    }

    /// <summary>
    /// 使用描述符, 位置与多个可能生效的诊断 ID 创建诊断位置锚点 (用于复用同一源码位置并保留对应 #pragma 抑制状态)
    /// </summary>
    public static DiagnosticInfo CreateLocationAnchor(
        DiagnosticDescriptor defaultDescriptor,
        Location? location,
        params string[] trackedSuppressionIds
    )
    {
        if (location is null || location == Location.None || location.IsInSource is false)
        {
            return new DiagnosticInfo(
                defaultDescriptor,
                HasLocation: false,
                FilePath: string.Empty,
                TextSpan: default,
                LineSpan: default,
                MessageArgs: EquatableArray<string>.Empty,
                IsSuppressed: false,
                SuppressedIds: EquatableArray<string>.Empty
            );
        }

        var suppressed = GetPragmaSuppressedIds(location, trackedSuppressionIds);
        var lineSpan = location.GetLineSpan();
        var normalizedSuppressedIds =
            suppressed.Count == 0
                ? EquatableArray<string>.Empty
                : new EquatableArray<string>(suppressed);
        return new DiagnosticInfo(
            defaultDescriptor,
            HasLocation: true,
            FilePath: location.SourceTree?.FilePath ?? lineSpan.Path ?? string.Empty,
            TextSpan: location.SourceSpan,
            LineSpan: lineSpan.Span,
            MessageArgs: EquatableArray<string>.Empty,
            IsSuppressed: suppressed.Contains(defaultDescriptor.Id),
            SuppressedIds: normalizedSuppressedIds
        );
    }

    /// <summary>
    /// 复用当前源码位置信息, 替换为新描述符与参数
    /// </summary>
    /// <param name="descriptor">新诊断描述符</param>
    /// <param name="messageArgs">消息格式化参数</param>
    /// <returns>新的诊断值模型</returns>
    public DiagnosticInfo WithDescriptor(
        DiagnosticDescriptor descriptor,
        params string[] messageArgs
    )
    {
        var suppressed =
            IsSuppressed && string.Equals(Descriptor.Id, descriptor.Id, StringComparison.Ordinal);
        if (suppressed is false && SuppressedIds.IsEmpty is false)
        {
            foreach (var id in SuppressedIds)
            {
                if (string.Equals(id, descriptor.Id, StringComparison.Ordinal))
                {
                    suppressed = true;
                    break;
                }
            }
        }
        return this with
        {
            Descriptor = descriptor,
            MessageArgs =
                messageArgs.Length == 0
                    ? EquatableArray<string>.Empty
                    : new EquatableArray<string>(messageArgs),
            IsSuppressed = suppressed,
        };
    }

    /// <summary>
    /// 在输出阶段还原为 Roslyn Diagnostic (已通过 #pragma warning disable 抑制时返回 null)
    /// </summary>
    /// <returns>Roslyn 诊断实例, 或已被抑制时返回 null</returns>
    public Diagnostic? ToDiagnostic()
    {
        if (IsSuppressed)
            return null;

        var location = HasLocation ? Location.Create(FilePath, TextSpan, LineSpan) : Location.None;
        if (MessageArgs.IsEmpty)
            return Diagnostic.Create(Descriptor, location);

        var args = new object[MessageArgs.Count];
        for (var i = 0; i < MessageArgs.Count; i++)
            args[i] = MessageArgs[i];
        return Diagnostic.Create(Descriptor, location, args);
    }

    /// <summary>
    /// 上报诊断到 SourceProductionContext (自动忽略已通过 #pragma warning disable 抑制的告警)
    /// </summary>
    /// <param name="context">源输出上下文</param>
    public void ReportTo(SourceProductionContext context)
    {
        if (ToDiagnostic() is { } diagnostic)
            context.ReportDiagnostic(diagnostic);
    }

    private static bool IsPragmaSuppressed(Location location, string diagnosticId)
    {
        var suppressed = GetPragmaSuppressedIds(location, new[] { diagnosticId });
        return suppressed.Count > 0;
    }

    private static System.Collections.Generic.List<string> GetPragmaSuppressedIds(
        Location location,
        string[] diagnosticIds
    )
    {
        var result = new System.Collections.Generic.List<string>();
        if (diagnosticIds.Length == 0)
            return result;

        var tree = location.SourceTree;
        if (tree is null)
            return result;

        // Location.Create(filePath, span, lineSpan) 不关联 SyntaxTree, 不会自动套用 #pragma warning disable;
        // 仅沿编译指令链表遍历到目标位置, 避免全树 Trivia 扫描开销
        if (tree.GetRoot() is not Microsoft.CodeAnalysis.CSharp.CSharpSyntaxNode root)
            return result;

        var disabledStates = new bool[diagnosticIds.Length];
        var targetStart = location.SourceSpan.Start;
        for (
            var directive = root.GetFirstDirective();
            directive is not null;
            directive = directive.GetNextDirective()
        )
        {
            if (directive.SpanStart > targetStart)
                break;

            if (
                directive
                is not Microsoft.CodeAnalysis.CSharp.Syntax.PragmaWarningDirectiveTriviaSyntax pragma
            )
                continue;

            var isDisable = pragma.DisableOrRestoreKeyword.IsKind(
                Microsoft.CodeAnalysis.CSharp.SyntaxKind.DisableKeyword
            );
            if (pragma.ErrorCodes.Count == 0)
            {
                for (var i = 0; i < disabledStates.Length; i++)
                    disabledStates[i] = isDisable;
                continue;
            }

            foreach (var code in pragma.ErrorCodes)
            {
                var codeText = code.ToString().Trim();
                for (var i = 0; i < diagnosticIds.Length; i++)
                {
                    if (
                        string.Equals(
                            codeText,
                            diagnosticIds[i],
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        disabledStates[i] = isDisable;
                    }
                }
            }
        }

        for (var i = 0; i < diagnosticIds.Length; i++)
        {
            if (disabledStates[i])
                result.Add(diagnosticIds[i]);
        }
        return result;
    }
}
