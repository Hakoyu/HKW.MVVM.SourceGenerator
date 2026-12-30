# HKW.MVVM.SourceGenerator

基于 `CommunityToolkit.Mvvm` 的 MVVM 源代码生成器，并附带一套独立的依赖注入源生成器。项目结合 Roslyn Source Generator 与 Fody：MVVM 部分在编译期间为 `ObservableObject` 派生类生成属性通知、命令和响应式计算属性相关代码，并在程序集构建阶段完成必要的 IL 重写；DI 部分则完全基于 Roslyn Source Generator，为 `Microsoft.Extensions.DependencyInjection` 生成显式的 `IServiceCollection` 注册工厂代码，不涉及 Fody 或反射。

两部分相互独立，可以只使用其中一个。

## 功能

MVVM：

- 使用 `[ObservableProperty]` 为可写属性生成属性变更通知逻辑。
- 使用 `[NotifyPropertyChangeFrom]` 将一个或多个属性的变更传播到只读计算属性，并支持缓存计算结果。
- 使用 `[RelayCommand]` 生成同步或异步命令属性，支持属性/方法型 `CanExecute`（含 `[NotifyCanExecuteChangedFor]` 联动）、命令参数、异步 `CancellationToken`、`IncludeCancelCommand` 与并发选项。
- 使用 `[ObservableAsProperty]` 将 `HKW.MVVM` 的 `ObservableAsPropertyHelper<T>` 暴露为只读属性。

依赖注入：

- 使用 `DIConfigurationBase.Register*` 系列方法在 `Configure` 中标记服务注册，支持瞬态、作用域、单例和延迟单例。
- 使用 `[DICustomServiceRegistrar]` 将自定义泛型注册方法的指定类型参数注册为瞬态服务。
- 继承 `DIConfigurationBase` 声明配置类型，生成器为其生成 `Build()` / `Build(IServiceCollection)`，直接产出面向 `Microsoft.Extensions.DependencyInjection` 的显式工厂代码。
- 使用 `[DIConstructor]` 在多构造函数类型中选择注入使用的构造函数。
- 使用 `[DIProperty]` 标记需要属性注入的属性，支持 `init` 访问器。
- 使用 `[DIMethod]` 标记对象构建与属性注入完成后自动执行的方法，支持方法参数注入和 `Order` 排序。
- 自动识别构造函数参数中的 `Lazy<T>` 和 `IEnumerable<T>`，分别映射为延迟解析和多实现解析。
- 支持使用 `[DIConfiguration(StrictValidation = true)]` 开启编译期严格依赖完整性校验（`HKWDI0013`）。

## 安装

Roslyn 源生成器面向 `.NET Standard 2.0`，可由 Visual Studio 的编译器宿主加载和调试。`HKW.MVVM.SourceGenerator` 同时提供轻量运行时程序集（包含特性、`DIConfigurationBase` 与 `DIServiceProvider`），请不要为其设置 `PrivateAssets="all"`，以确保运行时程序集能正常传递到启动项目输出目录。在需要使用生成器的应用或类库项目中添加以下包引用，版本号请根据实际发布版本调整：

```xml
<ItemGroup>
  <PackageReference Include="HKW.MVVM" Version="0.2.1" />
  <PackageReference Include="HKW.MVVM.SourceGenerator" Version="0.3.0" />
  <PackageReference Include="CommunityToolkit.Mvvm" Version="8.4.2" PrivateAssets="all" />
  <PackageReference Include="Fody" Version="6.9.3" PrivateAssets="all" />
</ItemGroup>
```

在项目根目录添加 `FodyWeavers.xml`，启用本项目的 Fody weaver：

```xml
<Weavers xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:noNamespaceSchemaLocation="FodyWeavers.xsd">
  <HKW.MVVM.SourceGenerator />
</Weavers>
```

### 禁用 CommunityToolkit.Mvvm 的源生成器

本项目复用了 `CommunityToolkit.Mvvm` 的特性和运行时类型，但会自行处理相关生成逻辑。NuGet 包的 `buildTransitive` 目标会在 `CoreCompile` 前自动移除 CommunityToolkit.Mvvm 的 Source Generator，无需在使用项目中重复添加 Target。

## 快速开始

生成器只处理继承自 `ObservableObject` 且声明为 `partial` 的类：

```csharp
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HKW.MVVM.SourceGenerator;

public partial class UserViewModel : ObservableObject
{
    [ObservableProperty]
    public string Name { get; set; } = string.Empty;

    [NotifyPropertyChangeFrom(nameof(Name))]
    public bool IsNameValid => !string.IsNullOrWhiteSpace(Name);

    [RelayCommand(CanExecute = nameof(IsNameValid))]
    private void Save()
    {
        // 保存数据
    }
}
```

Roslyn 会为这个类生成一个同名的 `partial` 文件，经 Fody 重编织后生成以下代码。

```csharp
public partial class UserViewModel
{
    private UserViewModelObservableObjectHelper _userViewModelObservableHelper = default!;
    private object? _userViewModelObservableHelperSyncRoot = default;

    [EditorBrowsable(EditorBrowsableState.Never)]
    protected UserViewModelObservableObjectHelper UserViewModelObservableHelper =>
        Volatile.Read(ref _userViewModelObservableHelper)
        ?? LazyInitializer.EnsureInitialized(
            ref _userViewModelObservableHelper!,
            ref _userViewModelObservableHelperSyncRoot,
            () => new(this)
        );

    public RelayCommand SaveCommand =>
        LazyInitializer.EnsureInitialized(
            ref UserViewModelObservableHelper._saveCommand!,
            () => new RelayCommand(Save, () => IsNameValid)
        );

    // Fody 直接复用编译器生成的自动属性后备字段 <Name>k__BackingField, 将 setter 重定向至 Helper
    [ObservableProperty]
    public string Name
    {
        get
        {
            return <Name>k__BackingField;
        }
        set
        {
            UserViewModelObservableHelper.SetPropertyName(ref <Name>k__BackingField, value);
        }
    }
    partial void OnNameChanging(string oldValue, string newValue, ref bool cancel);
    partial void OnNameChanged(string oldValue, string newValue);

    // 生成一个类型专用 ObservableHelper
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected sealed partial class UserViewModelObservableObjectHelper
    {
        private readonly UserViewModel _source;
        public RelayCommand _saveCommand = default!;

        public UserViewModelObservableObjectHelper(UserViewModel source)
        {
            _source = source;
        }

        private void NotifyIsNameValidChanging()
        {
            _source.OnPropertyChanging(MyApp_PropertyChangingArgsCache.IsNameValid);
        }

        private void NotifyIsNameValidChanged()
        {
            _source.OnPropertyChanged(MyApp_PropertyChangedArgsCache.IsNameValid);
            _saveCommand?.NotifyCanExecuteChanged();
        }

        public void SetPropertyName(ref string backingField, string newValue)
        {
            if (global::System.Collections.Generic.EqualityComparer<string>.Default
                .Equals(backingField, newValue))
                return;

            var oldValue = backingField;
            var cancel = false;
            _source.OnNameChanging(oldValue, newValue, ref cancel);
            if (cancel)
            {
                _source.OnPropertyChanged(MyApp_PropertyChangedArgsCache.Name);
                return;
            }

            _source.OnPropertyChanging(MyApp_PropertyChangingArgsCache.Name);
            NotifyIsNameValidChanging();
            backingField = newValue;
            _source.OnNameChanged(oldValue, newValue);
            _source.OnPropertyChanged(MyApp_PropertyChangedArgsCache.Name);
            NotifyIsNameValidChanged();
        }
    }
}
```

> 注：生成器会同时为当前程序集生成 `internal static class <AssemblyName>_PropertyChangingArgsCache` 与 `<AssemblyName>_PropertyChangedArgsCache`，静态复用全部 `PropertyChangingEventArgs` / `PropertyChangedEventArgs` 实例以避免重复堆分配。

## 属性变更通知

`[ObservableProperty]` 应用于自动实现属性（必须同时具有 `get` 与非 `init` 的 `set`，Fody 会直接复用原自动属性后备字段 `<PropertyName>k__BackingField`，天然保留其上的 `[field: ...]` 自定义特性、`[field: NonSerialized]` 标志与所有构造函数初始化指令）。对于下面的输入：

```csharp
[ObservableProperty]
public int Age { get; set; }
```

生成器会在 helper 中生成完整的 setter 逻辑：

```csharp
public void SetPropertyAge(ref int backingField, int newValue)
{
    if (EqualityComparer<int>.Default.Equals(backingField, newValue))
        return;

    var oldValue = backingField;
    var cancel = false;
    _source.OnAgeChanging(oldValue, newValue, ref cancel);
    if (cancel)
    {
        // 取消赋值时触发一次 OnPropertyChanged, 通知 UI 双向绑定回滚显示旧值
        _source.OnPropertyChanged(MyApp_PropertyChangedArgsCache.Age);
        return;
    }

    _source.OnPropertyChanging(MyApp_PropertyChangingArgsCache.Age);
    backingField = newValue;
    _source.OnAgeChanged(oldValue, newValue);
    _source.OnPropertyChanged(MyApp_PropertyChangedArgsCache.Age);
}

partial void OnAgeChanging(int oldValue, int newValue, ref bool cancel);
partial void OnAgeChanged(int oldValue, int newValue);
```

Fody 随后把原属性重写为等价的调用：

```csharp
[ObservableProperty]
public int Age
{
    get
    {
        return <Age>k__BackingField;
    }
    set
    {
        UserViewModelObservableHelper.SetPropertyAge(ref <Age>k__BackingField, value);
    }
}
```

### 依赖属性通知

`[NotifyPropertyChangeFrom]` 应用于只读属性，并通过参数指定依赖属性（多级或菱形依赖会按拓扑顺序去重执行，确保每个受影响属性在单次赋值中仅通知一次且始终读取最新缓存值）。下面的输入：

```csharp
[NotifyPropertyChangeFrom(nameof(FirstName), nameof(LastName))]
public string FullName => $"{FirstName} {LastName}";
```

会为 `FirstName` 和 `LastName` 的变更分别接入以下通知方法：

```csharp
private void NotifyFullNameChanging()
{
    _source.OnPropertyChanging(MyApp_PropertyChangingArgsCache.FullName);
}

private void NotifyFullNameChanged()
{
    _source.OnPropertyChanged(MyApp_PropertyChangedArgsCache.FullName);
}
```

因此，带有 `[ObservableProperty]` 的 `FirstName` setter 的关键部分等价于：

```csharp
// SetPropertyFirstName
_source.OnPropertyChanging(MyApp_PropertyChangingArgsCache.FirstName);
NotifyFullNameChanging();
backingField = newValue;
_source.OnPropertyChanged(MyApp_PropertyChangedArgsCache.FirstName);
NotifyFullNameChanged();
...
// SetPropertyLastName
_source.OnPropertyChanging(MyApp_PropertyChangingArgsCache.LastName);
NotifyFullNameChanging();
backingField = newValue;
_source.OnPropertyChanged(MyApp_PropertyChangedArgsCache.LastName);
NotifyFullNameChanged();
```

`FullName` 的 getter 保持用户定义的计算表达式：

```csharp
public string FullName => $"{FirstName} {LastName}";
```

默认情况下每次读取都会计算表达式。使用缓存模式时，下面的输入：

```csharp
[NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(Name))]
public bool IsNameValid => !string.IsNullOrWhiteSpace(Name);
```

会额外在外层类生成计算方法，并在 helper 中生成缓存字段和初始化代码：

```csharp
// 外层类中生成
[EditorBrowsable(EditorBrowsableState.Never)]
private bool GetIsNameValid()
{
    return !string.IsNullOrWhiteSpace(Name);
}

// Helper 中生成
public bool _isNameValidCache = default!;

private void NotifyIsNameValidChanged()
{
    _isNameValidCache = _source.GetIsNameValid();
    _source.OnPropertyChanged(MyApp_PropertyChangedArgsCache.IsNameValid);
}

public UserViewModelObservableObjectHelper(UserViewModel source)
{
    _source = source;
    _isNameValidCache = _source.GetIsNameValid();
}
```

Fody 会把原属性 getter 重写为读取缓存字段：

```csharp
public bool IsNameValid => UserViewModelObservableHelper._isNameValidCache;
```

`OnFirstChange` 的生成代码不在 helper 构造函数中初始化缓存，而是在第一次关联属性变更时执行 `_source.GetIsNameValid()` 并写入缓存（首次关联属性变更前读取该属性将返回缓存字段默认值 `default!`）。

- `Disable`：不缓存，默认模式。
- `Enable`：对象初始化时计算并缓存。
- `OnFirstChange`：第一次关联属性变更时计算并开始缓存（首次变更前返回 `default!`）。

## 命令生成

`[RelayCommand]` 应用于实例方法或任意访问性的 `static` 方法（均生成非静态的公开命令属性以便用于数据绑定）。同步方法最多只能有一个参数；下面的输入：

```csharp
[RelayCommand]
private void Select(int value)
{
    SelectedValue = value;
}
```

会生成命令字段和公开属性：

```csharp
public RelayCommand<int> _selectCommand = default!;

public RelayCommand<int> SelectCommand => LazyInitializer.EnsureInitialized(
    ref UserViewModelObservableHelper._selectCommand!,
    () => new RelayCommand<int>(x => Select(x))
);
```

无参数命令带 `CanExecute` 时：

```csharp
private bool CanRefresh { get; set; }
[RelayCommand(CanExecute = nameof(CanRefresh))]
private async Task RefreshAsync()
{
    await LoadAsync();
}
```

会生成：

```csharp
public AsyncRelayCommand _refreshCommand = default!;

public AsyncRelayCommand RefreshCommand => LazyInitializer.EnsureInitialized(
    ref UserViewModelObservableHelper._refreshCommand!,
    () => new AsyncRelayCommand(RefreshAsync, () => CanRefresh)
);
```

此外，`[RelayCommand]` 还支持：

- **静态方法支持**：支持在任意访问性的 `static` 方法上标注 `[RelayCommand]`，生成器仍会产出非静态的 `public` 命令属性用于实例绑定；当静态命令未捕获实例成员时，会自动生成 `static` lambda 以消除闭包分配。
- **异步 `CancellationToken` 与取消命令**：异步 `Task` 方法可声明 `(CancellationToken)` 或 `(T, CancellationToken)` 参数；指定 `IncludeCancelCommand = true` 时额外生成 `ICommand {Name}CancelCommand` 属性（若方法未接收 `CancellationToken` 参数则报告 `HKWMVVM0019`）。
- **异步执行选项**：支持在异步命令上设置 `AllowConcurrentExecutions = true` 与 `FlowExceptionsToTaskScheduler = true`（若用于同步 `void` 方法则报告 `HKWMVVM0018`）。
- **方法型 `CanExecute` 与 `[NotifyCanExecuteChangedFor]`**：`CanExecute` 除了指向可观察属性外，也可指向返回 `bool` 的无参或同参实例/静态方法（签名不匹配时报告 `HKWMVVM0017`），并可在关联可观察属性上通过 `[NotifyCanExecuteChangedFor(nameof(XxxCommand))]` 自动触发 `NotifyCanExecuteChanged()`。

## 响应式计算属性

`[ObservableAsProperty]` 适用于只读属性。属性表达式必须创建 `ObservableAsPropertyHelper<T>`，并以 `.Value` 结尾。下面的输入：

```csharp
using HKW.MVVM.SourceGenerator;

[ObservableAsProperty]
public string UpperName =>
    this.WhenAnyValue(x => x.Name)
        .Select(x => x.ToUpperInvariant())
        .ToProperty(this, nameof(UpperName))
        .Value;
```

会生成外层类初始化方法、helper 字段和构造函数初始化代码：

```csharp
// 外层类中生成
[EditorBrowsable(EditorBrowsableState.Never)]
private global::HKW.MVVM.ObservableAsPropertyHelper<string> InitializeUpperNameOAPH()
{
    return this.WhenAnyValue(x => x.Name)
        .Select(x => x.ToUpperInvariant())
        .ToProperty(this, nameof(UpperName));
}

// Helper 中生成
public global::HKW.MVVM.ObservableAsPropertyHelper<string> _upperNameOAPH = default!;

public UserViewModelObservableObjectHelper(UserViewModel source)
{
    _source = source;
    _upperNameOAPH = _source.InitializeUpperNameOAPH();
}
```

Fody 会将原属性 getter 重写为读取 helper 的 `Value`：

```csharp
public string UpperName => UserViewModelObservableHelper._upperNameOAPH.Value;
```

## 依赖注入生成

`DIGenerator` 是独立于 MVVM 部分的源生成器，基于标记 API 收集当前程序集内的服务注册声明，并为每个直接继承 `DIConfigurationBase` 的类型生成显式的 `Microsoft.Extensions.DependencyInjection.IServiceCollection` 注册代码。整个过程只产生普通 C# 代码，不依赖反射，也不经过 Fody。

### 声明配置

```csharp
using HKW.MVVM.SourceGenerator;
using Microsoft.Extensions.DependencyInjection;

public partial class AppServices : DIConfigurationBase
{
    protected override void Configure(IServiceCollection services)
    {
        Register<ILogger, ConsoleLogger>();
        RegisterScoped<IRequestContext, RequestContext>();
        RegisterLazySingleton<ICache, MemoryCache>();
    }
}
```

配置类型必须是：

- 直接继承 `DIConfigurationBase`；
- 顶层类型（不能是嵌套类型）；
- 非抽象的 `partial` 类；
- 非泛型；
- 具有 `public` 或 `internal` 无参数构造函数。

生成器会重写注册方法：

```csharp
public partial class AppServices
{
    public override IServiceCollection Build(IServiceCollection services);
    public override DIServiceProvider BuildServiceProvider();
    public override DIServiceProvider BuildServiceProvider(ServiceProviderOptions options);
}
```

创建配置实例后，基类的 `Build()` 会创建新的 `ServiceCollection`；`Build(IServiceCollection)` 接受一个已存在的服务集合，写入注册后返回同一个实例，便于和其他注册来源组合：

```csharp
var configuration = new AppServices();
var services = configuration.Build();
// 或者传入自定义的服务集合
var services = new ServiceCollection();
configuration.Build(services);
```

也可以跳过 Microsoft DI 的运行时容器，直接创建源生成的轻量 Provider：

```csharp
using var provider = new AppServices().BuildServiceProvider();
var logger = provider.GetRequiredService<ILogger>();

using var scope = provider.CreateScope();
var requestContext = scope.ServiceProvider.GetRequiredService<IRequestContext>();
```

`BuildServiceProvider()` 会复用 `Build(IServiceCollection)` 创建服务集合，并执行一次 `Configure(IServiceCollection)`，因此其中的普通语句和自定义注册方法副作用仍会发生。轻量 Provider 包含生成器识别到的 `Register*` 注册，也接受通过工厂方法添加的手动注册：

```csharp
services.AddSingleton<IClock>(_ => new SystemClock());
services.AddScoped<IHandler>(provider =>
    new Handler(provider.GetRequiredService<IClock>()));
```

`BuildServiceProvider()` 会将 `Build(IServiceCollection)` 收集到的手动工厂和源生成工厂统一交给 sealed `DIServiceProvider`；服务类型通过预构建索引查询。`DIServiceProvider` 会在创建时检查每个描述符是否为非 keyed、闭合服务类型且具有 `ImplementationFactory`。工厂沿用 Transient、Scoped 或 Singleton 生命周期，并可解析其他手动或源生成服务。类型注册（如 `AddSingleton<TService, TImplementation>()`）、实例注册和 keyed service 不受支持；遇到这些描述符时会立即抛出 `InvalidOperationException`。原有 `Build()` 仍可与 Microsoft DI 配合以支持全部描述符形式。

可通过本库的 `ServiceProviderOptions` 启用与 Microsoft Provider 对应的验证：

```csharp
using var provider = new AppServices().BuildServiceProvider(
    new HKW.MVVM.SourceGenerator.ServiceProviderOptions
    {
        ValidateScopes = true,
        ValidateOnBuild = true,
    });
```

`ValidateScopes` 禁止从根 Provider 解析 Scoped 服务，也会阻止 Singleton 直接或间接捕获 Scoped 服务。`ValidateOnBuild` 在创建 Provider 时验证生成器静态已知的依赖图，并聚合错误，但不会实例化服务或执行用户工厂。无法静态分析的工厂依赖仍在实际解析时验证。

若希望在**编译期**直接拦截漏注册的单值必需依赖，可在配置类上标注 `[DIConfiguration(StrictValidation = true)]`（未注册的非内建、非 `IEnumerable<T>` 依赖将报告 `HKWDI0013`，`Configure` 内显式调用的 `services.Add*<T>(...)` 会自动纳入已知服务集合）。

无参数的 `Register*` 方法只是编译期标记，本身不执行任何操作。生成器只收集 `Configure(IServiceCollection)` 方法中的直接 `Register*` 调用。标准 `AddTransient`、`AddScoped` 和 `AddSingleton` 工厂由 `Build(IServiceCollection)` 在运行时收集，生成器不分析其 lambda 或依赖关系，因此它们不进入 `ValidateOnBuild` 的静态依赖图；相关错误会在实际解析服务时暴露。

自定义泛型方法可以使用 `[DICustomServiceRegistrar]` 指定需要注册的泛型参数。生成器会分析该方法在 `Configure` 中的闭合泛型调用，并按指定参数生成瞬态注册；方法体仍会在 `Configure` 执行时正常运行：

```csharp
protected override void Configure(IServiceCollection services)
{
    RegisterMVVM<MainViewModel, MainView>();
}

[DICustomServiceRegistrar(nameof(TViewModel))]
private void RegisterMVVM<TViewModel, TView>()
    where TViewModel : class
    where TView : Control, new()
{
    ViewLocator.Register<TViewModel, TView>();
}
```

`DICustomServiceRegistrarAttribute` 接受一个或多个泛型参数名称。指定的参数必须在 `Configure` 调用处闭合为可注册的实现类型。仅传名称时默认使用 `Normal`（瞬态）注册；也可以为每个名称单独指定注册方式：

```csharp
[DICustomServiceRegistrar(
    [nameof(TViewModel), nameof(TCache)],
    [DIServiceRegistration.Scoped, DIServiceRegistration.LazySingleton]
)]
private void RegisterMVVM<TViewModel, TCache>()
    where TViewModel : class
    where TCache : class { }
```

该重载分别传入 `GenericNames` 数组与等长的 `Registrations` 数组并按索引一一对应。可用方式为 `Normal`、`Scoped`、`Singleton` 和 `LazySingleton`。

### 生命周期

| 标记方法 | 生命周期 | 对应 `IServiceCollection` 扩展 |
|---|---|---|
| `Register<T>()` / `Register<TService, TImplementation>()` | Transient | `AddTransient` |
| `RegisterScoped<T>()` / `RegisterScoped<TService, TImplementation>()` | Scoped | `AddScoped` |
| `RegisterSingleton<T>()` / `RegisterSingleton<TService, TImplementation>()` | Singleton | `AddSingleton` |
| `RegisterLazySingleton<T>()` / `RegisterLazySingleton<TService, TImplementation>()` | Singleton | `AddSingleton` |

单类型重载（如 `Register<T>()`）等价于 `Register<T, T>()`，把 `T` 既作为服务类型也作为实现类型注册。

轻量 Provider 的生命周期规则与上表一致：

- Transient 每次解析创建，并由创建它的根容器或 scope 追踪释放；
- Scoped 在每个 scope 内只创建一次，从根容器直接解析时归根作用域；
- Singleton 和 LazySingleton 语义等价，均对应 `AddSingleton(factory)`，在容器首次解析该服务时线程安全地延迟创建一次（不会在 `BuildServiceProvider()` 时预热实例化），工厂返回的 `null` 也会被缓存；
- 同一服务类型有多个实现时，单项解析返回最后一个注册，`IEnumerable<T>` 按声明顺序返回全部；显式注册的 `IEnumerable<T>` 优先，任意未注册的闭合 `IEnumerable<T>` 返回空数组；
- Provider 内置提供 `IServiceProvider`、`IServiceScopeFactory` 和 `IServiceProviderIsService`；
- Provider/scope 按创建逆序释放并按引用去重；同时实现 `IDisposable` 与 `IAsyncDisposable`，调用 `DisposeAsync()` 时优先异步释放；释放失败时仍会继续处理剩余服务并汇总多个异常；
- Provider/scope 释放后继续解析会抛出 `ObjectDisposedException`，释放竞态中新创建的 disposable 会被立即释放，循环依赖会抛出包含依赖链的 `InvalidOperationException`。

### 构造函数选择

- 未标注 `[DIConstructor]` 时，自动筛选对当前程序集可见（`public`、`internal` 或 `protected internal`）的实例构造函数；若唯一可见则直接选用（忽略 `private` / `protected` 辅助构造函数）。
- 存在多个可见实例构造函数时，必须且只能有一个标注 `[DIConstructor]`。
- 选中的构造函数必须是 `public`、`internal` 或 `protected internal`。

```csharp
public sealed class Greeter
{
    public Greeter() { }

    [DIConstructor]
    internal Greeter(ILogger logger)
    {
        ...
    }
}
```

### 属性注入

标注 `[DIProperty]` 的属性会在对象初始化器中被赋值：

```csharp
public sealed class Greeter
{
    [DIProperty]
    public ILogger Logger { get; init; } = null!;
}
```

- 只扫描实现类型及其在**当前程序集**内声明的基类；引用其他程序集的基类会被忽略。
- 属性必须具有 `public`、`internal` 或 `protected internal` 的 setter（含 `init`），否则报告 `HKWDI0002` 并跳过该服务的整个注册。
- 派生类 `override` 基类已标注 `[DIProperty]` 的虚属性时，仅在对象初始化器中赋值一次；派生类使用 `new` 隐藏基类已标注 `[DIProperty]` 的普通可写属性时，基类属性会在对象构建后通过基类强转赋值（若被隐藏的基类属性为 `init` 访问器，则报告 `HKWDI0002`）。
- 不支持静态属性和索引器。

### 方法注入

标注 `[DIMethod]` 的实例方法会在构造函数执行和 `[DIProperty]` 属性赋值之后被依次调用，方法参数按与构造函数相同的规则解析：

```csharp
public sealed class Greeter
{
    [DIMethod]
    internal void Initialize(ILogger logger, IEnumerable<IHandler> handlers)
    {
        ...
    }
}
```

- 只扫描实现类型及其在**当前程序集**内声明的基类，按基类到派生类的顺序收集。
- 方法必须是非静态、非泛型、返回 `void`、可访问性不低于 `internal`，且参数不能包含 `ref`、`out` 或 `in`，否则报告 `HKWDI0012` 并跳过该服务的注册。
- 同一个类型可以标记多个方法，默认按声明顺序执行；使用 `[DIMethod(Order = -1)]` 或 `[DIMethod(-1)]` 指定执行顺序，`Order` 越小越先执行，相同时基类先于派生类。
- 派生类重写已标记的虚方法时，同一虚方法槽位只调用一次；若重写方法再次标注 `[DIMethod]`，则以新的 `Order` 参与排序。
- 方法参数同样参与编译期循环依赖（`HKWDI0010`）、Singleton 捕获 Scoped 服务（`HKWDI0011`）检测，以及轻量 Provider 的 `ValidateOnBuild` 静态验证。

### 参数解析

构造函数参数、标注属性和 `[DIMethod]` 方法参数按以下规则解析：

| 类型 | 生成的解析代码 |
|---|---|
| `T` | `serviceProvider.GetRequiredService<T>()` |
| `Lazy<T>` | `new Lazy<T>(() => serviceProvider.GetRequiredService<T>())` |
| `IEnumerable<T>` | `serviceProvider.GetServices<T>()` |

`Lazy<T>` 和 `IEnumerable<T>` 之外的其他集合类型（如 `List<T>`、数组）按普通服务解析，不做特殊处理。

## 使用限制

MVVM：

- 目标类必须继承 `CommunityToolkit.Mvvm.ComponentModel.ObservableObject`，并声明为 `partial`（若为嵌套类，其外层容器类型也须为 `partial`；若类内没有任何需要源生成的 MVVM 成员，则不会生成冗余分部代码或嵌套 Helper）。
- `[ObservableProperty]` 只能用于非静态自动实现属性（同时具备无自定义方法体的 `get` 与非 `init` 的 `set`；用于 `static` 属性会报告 `HKWMVVM0020`）。
- `[NotifyPropertyChangeFrom]` 和 `[ObservableAsProperty]` 只能用于非静态只读属性（用于 `static` 属性会报告 `HKWMVVM0020`），且 `[NotifyPropertyChangeFrom]` 不能形成循环通知依赖。
- `[RelayCommand]` 支持实例方法与任意访问性的 `static` 方法（均生成非静态命令属性），标注的方法返回类型只能是 `void` 或非泛型 `Task`；同步方法最多 1 个参数，异步方法支持 `()`、`(CancellationToken)`、`(T)` 或 `(T, CancellationToken)`；方法名若以 `Async` 结尾会自动剥离 `Async` 后缀再拼接 `Command`（且同一类内生成的命令属性名不能重复）；`CanExecute` 需指向当前类或基类中的可观察属性或签名兼容的 `bool` 方法。
- 使用 `[ObservableAsProperty]` 时需要引用 `HKW.MVVM`，属性返回值表达式基于语法树解析，必须调用 `ToProperty(...)` 并访问 `.Value`。
- 必须移除 `CommunityToolkit.Mvvm` 自带的源生成器，否则可能产生重复成员或编译冲突。

依赖注入：

- 配置类必须直接继承 `DIConfigurationBase`，并满足顶层、非抽象、`partial`、非泛型和可访问无参数构造函数等约束。
- `Register*` 调用只有直接出现在 `Configure(IServiceCollection)` 中才会被收集；自定义泛型注册方法应使用 `[DICustomServiceRegistrar]`。
- `[DIMethod]` 只支持非静态、非泛型、返回 `void` 且无 `ref`/`out`/`in` 参数的实例方法；异步方法需要在方法内部自行调度。
- 泛型服务/实现类型、开放泛型定义暂不支持。
- 轻量 Provider 只接受具有 `ImplementationFactory` 的非 keyed 手写 `ServiceDescriptor`；类型/实例描述符、keyed service 和开放泛型不受支持，需要这些功能时请继续使用 `Build()` 与 Microsoft DI。
- `ValidateOnBuild` 只验证生成器能够静态描述的依赖，不执行用户工厂；完全不透明的工厂依赖仅能在解析时发现。
- 引用其他程序集的实现类型只有在只有一个可访问构造函数时才能使用；`[DIConstructor]`/`[DIProperty]`/`[DIMethod]` 只对当前编译中的类型成员生效。

## 开发与验证

- 仓库包含运行时库（`HKW.MVVM.SourceGenerator`）、Roslyn 源生成器（`HKW.MVVM.SourceGenerator.Generators`）、Fody weaver（`HKW.MVVM.SourceGenerator.Fody`）和测试项目（`HKW.MVVM.SourceGenerator.Tests`）。
- 打包时，`HKW.MVVM.SourceGenerator` 将纯净的运行时程序集打入 `lib/netstandard2.0/` 与 `lib/netstandard2.1/`，将源生成器与辅助库打入 `analyzers/dotnet/cs/`，将 Fody weaver 打入 `weaver/`，避免将 Roslyn 编译期依赖带入运行时或 AOT 构建。
- 使用 `dotnet build HKW.MVVM.SourceGenerator` 即可编译运行时库、源生成器和 Fody weaver。
- 完整解决方案支持 `dotnet build`，无需打开 Visual Studio 或禁用 Fody。在仓库根目录执行：

  ```powershell
  dotnet build .\HKW.MVVM.SourceGenerator.sln
  dotnet test .\HKW.MVVM.SourceGenerator.sln --no-build --filter "FullyQualifiedName~MVVMGeneratorTests"
  ```

### `dotnet build` 的 Fody 编译问题

- 若出现 `Failed to resolve System.Diagnostics.DebuggerBrowsableState`，原因是旧版 weaver 通过 `typeof(...)` 导入了构建宿主的运行时类型，而不是目标框架的类型，导致 Fody 织入时无法解析引用。这不是 Fody 不支持 `dotnet build`。
- 当前代码已修复：使用 Fody 的 `FindTypeDefinition` 从目标框架解析 `GeneratedCodeAttribute` 和 `DebuggerBrowsableAttribute`，再导入构造函数；枚举参数使用该构造函数的参数类型，不再通过宿主反射导入。

## 许可证

[MIT](LICENSE.txt)
