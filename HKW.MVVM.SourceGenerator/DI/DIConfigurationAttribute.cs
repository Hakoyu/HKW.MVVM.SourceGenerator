namespace HKW.MVVM.SourceGenerator;

/// <summary>
/// 配置依赖注入源生成器的编译期分析选项
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class DIConfigurationAttribute : Attribute
{
    /// <summary>
    /// 获取或设置是否在编译期严格校验所有非内建单值依赖均已在当前配置中显式注册
    /// </summary>
    public bool StrictValidation { get; set; }
}
