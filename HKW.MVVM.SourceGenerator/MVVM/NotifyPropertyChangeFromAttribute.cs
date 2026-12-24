namespace HKW.MVVM.SourceGenerator;

/// <summary>
/// 从目标属性通知当前属性改变
/// <para>
/// 示例1:
/// <code><![CDATA[
/// [NotifyPropertyChangeFrom(nameof(Name))]
/// public bool IsValidName => string.IsNullOrWhiteSpace(Name) is false;
/// ]]></code>
/// 生成代码:
/// <code><![CDATA[
/// public void SetPropertyName(ref string backingField, string newValue)
/// {
///     ...
///     NotifyIsValidNameChanging();
///     backingField = newValue;
///     ...
///     NotifyIsValidNameChanged();
/// }
/// ]]></code>
/// </para>
/// <para>
/// 示例2:
/// <code><![CDATA[
/// [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(Name))]
/// public bool IsValidName => string.IsNullOrWhiteSpace(Name) is false;
/// ]]></code>
/// 生成代码:
/// <code><![CDATA[
/// // 外层类生成计算方法, Fody 将 IsValidName getter 重写为读取 Helper._isValidNameCache
/// [EditorBrowsable(EditorBrowsableState.Never)]
/// bool GetIsValidName()
/// {
///     return string.IsNullOrWhiteSpace(Name) is false;
/// }
///
/// // 嵌套 ObservableObjectHelper 内生成
/// public bool _isValidNameCache = default!;
/// void NotifyIsValidNameChanging()
/// {
///     _source.OnPropertyChanging(PropertyChangingArgsCache.IsValidName);
/// }
/// void NotifyIsValidNameChanged()
/// {
///     _isValidNameCache = _source.GetIsValidName();
///     _source.OnPropertyChanged(PropertyChangedArgsCache.IsValidName);
/// }
/// ]]></code>
/// </para>
/// </summary>
/// <remarks>
/// <see cref="CacheMode"/> 启用时会在嵌套 Helper 中生成缓存字段以提高读取性能
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed partial class NotifyPropertyChangeFromAttribute : Attribute
{
    /// <inheritdoc/>
    /// <param name="propertyName">属性名称</param>
    /// <param name="propertyNames">属性名称</param>
    public NotifyPropertyChangeFromAttribute(string propertyName, params string[] propertyNames)
    {
        PropertyNames = [propertyName, .. propertyNames];
    }

    /// <inheritdoc/>
    /// <param name="cacheMode">启用缓存</param>
    /// <param name="propertyName">属性名称</param>
    /// <param name="propertyNames">属性名称</param>
    public NotifyPropertyChangeFromAttribute(
        NotifyPropertyChangeFromCacheMode cacheMode,
        string propertyName,
        params string[] propertyNames
    )
    {
        PropertyNames = [propertyName, .. propertyNames];
        CacheMode = cacheMode;
    }

    /// <summary>
    /// 属性名称
    /// </summary>
    public string[] PropertyNames { get; }

    /// <summary>
    /// 缓存模式
    /// </summary>
    public NotifyPropertyChangeFromCacheMode CacheMode { get; }
}

/// <summary>
/// 缓存模式
/// </summary>
public enum NotifyPropertyChangeFromCacheMode
{
    /// <summary>
    /// 禁用
    /// </summary>
    Disable,

    /// <summary>
    /// 启用, 并在对象初始化时缓存
    /// </summary>
    Enable,

    /// <summary>
    /// 首次关联属性变更时才计算并缓存
    /// </summary>
    OnFirstChange,
}
