namespace HKW.MVVM.SourceGenerator;

/// <summary>
/// 将 <c>ObservableAsPropertyHelper&lt;T&gt;</c> 暴露为只读属性
/// <para>
/// 示例:
/// <code><![CDATA[
/// partial class MyViewModel : ObservableObject
/// {
///     [ObservableAsProperty]
///     public string FirstName =>
///         this.WhenAnyValue(x => x.Name)
///             .Where(n => string.IsNullOrWhiteSpace(n) is false)
///             .Select(n => n.Split(' ')[0])
///             .ToProperty(this, nameof(FirstName))
///             .Value;
/// }
/// ]]></code>
/// </para>
/// <para>
/// 生成并编织后等价代码:
/// <code><![CDATA[
/// partial class MyViewModel : ObservableObject
/// {
///     [ObservableAsProperty]
///     public string FirstName => MyViewModelObservableHelper._firstNameOAPH.Value;
///
///     [EditorBrowsable(EditorBrowsableState.Never)]
///     private ObservableAsPropertyHelper<string> InitializeFirstNameOAPH()
///     {
///         return this.WhenAnyValue(x => x.Name)
///             .Where(n => string.IsNullOrWhiteSpace(n) is false)
///             .Select(n => n.Split(' ')[0])
///             .ToProperty(this, nameof(FirstName));
///     }
/// }
/// ]]></code>
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ObservableAsPropertyAttribute : Attribute { }
