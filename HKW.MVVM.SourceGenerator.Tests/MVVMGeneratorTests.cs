using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HKW.MVVM;
using HKW.MVVM.SourceGenerator;

namespace HKW.MVVM.SourceGenerator.Tests;

[TestClass]
public sealed class MVVMGeneratorTests
{
    [TestMethod]
    public void RuntimeAssembly_DoesNotReferenceRoslynOrContainGenerators()
    {
        var runtimeAssembly = typeof(DIConfigurationBase).Assembly;
        var referencedNames = runtimeAssembly
            .GetReferencedAssemblies()
            .Select(static assemblyName => assemblyName.Name)
            .ToArray();

        Assert.IsFalse(
            referencedNames.Any(static name =>
                name is not null
                && (
                    name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)
                    || string.Equals(name, "HKW.SourceGeneratorUtils", StringComparison.Ordinal)
                )
            ),
            $"Runtime assembly should not reference Roslyn or HKW.SourceGeneratorUtils, actual: {string.Join(", ", referencedNames)}"
        );

        var exportedAndInternalTypes = runtimeAssembly.GetTypes();
        Assert.IsFalse(
            exportedAndInternalTypes.Any(static type =>
                type.Name is "DIGenerator" or "MVVMGenerator"
            ),
            "Runtime assembly should not contain Roslyn source generator types."
        );
    }

    [TestMethod]
    public void ObservableProperty_GeneratedFieldAttributesResolveAtRuntime()
    {
        var field = typeof(TestModel).GetField(
            "<Name>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic
        );
        Assert.IsNotNull(field);
        Assert.IsNull(
            typeof(TestModel).GetField("$Name", BindingFlags.Instance | BindingFlags.NonPublic)
        );

        var generatedCodes = field.GetCustomAttributes<GeneratedCodeAttribute>().ToArray();
        Assert.HasCount(1, generatedCodes);
        Assert.AreEqual("HKW.MVVM.SourceGenerator", generatedCodes[0].Tool);
        Assert.AreEqual(
            typeof(NotifyPropertyChangeFromAttribute).Assembly.GetName().Version?.ToString(),
            generatedCodes[0].Version
        );

        var debuggerBrowsables = field.GetCustomAttributes<DebuggerBrowsableAttribute>().ToArray();
        Assert.HasCount(1, debuggerBrowsables);
        Assert.AreEqual(DebuggerBrowsableState.Never, debuggerBrowsables[0].State);

        var getCacheMethod = typeof(TestModel).GetMethod(
            "GetIsNameValidCacheEnable",
            BindingFlags.Instance | BindingFlags.NonPublic
        );
        Assert.IsNotNull(getCacheMethod);
        Assert.AreEqual(
            EditorBrowsableState.Never,
            getCacheMethod.GetCustomAttribute<EditorBrowsableAttribute>()?.State
        );

        var initOaphMethod = typeof(TestModel).GetMethod(
            "InitializeUpperNameOAPH",
            BindingFlags.Instance | BindingFlags.NonPublic
        );
        Assert.IsNotNull(initOaphMethod);
        Assert.AreEqual(
            EditorBrowsableState.Never,
            initOaphMethod.GetCustomAttribute<EditorBrowsableAttribute>()?.State
        );

        var helperProperty = typeof(TestModel).GetProperty(
            "TestModelObservableHelper",
            BindingFlags.Instance | BindingFlags.NonPublic
        );
        Assert.IsNotNull(helperProperty);
        Assert.AreEqual(
            EditorBrowsableState.Never,
            helperProperty.GetCustomAttribute<EditorBrowsableAttribute>()?.State
        );

        var helperType = typeof(TestModel).GetNestedType(
            "TestModelObservableObjectHelper",
            BindingFlags.NonPublic
        );
        Assert.IsNotNull(helperType);
        Assert.AreEqual(
            EditorBrowsableState.Never,
            helperType.GetCustomAttribute<EditorBrowsableAttribute>()?.State
        );
    }

    [TestMethod]
    public void ObservableProperty_UpdatesValueAndRaisesPropertyChanged()
    {
        var model = new TestModel();
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        model.Name = "Alice";

        Assert.AreEqual("Alice", model.Name);
        CollectionAssert.Contains(changes, nameof(TestModel.Name));
        CollectionAssert.Contains(changes, nameof(TestModel.IsNameValid));
    }

    [TestMethod]
    public void ObservableProperty_DoesNotRaiseChangeForEqualValue()
    {
        var model = new TestModel { Name = "Alice" };
        var changeCount = 0;
        model.PropertyChanged += (_, _) => changeCount++;

        model.Name = "Alice";

        Assert.AreEqual(0, changeCount);
    }

    [TestMethod]
    public void ObservableProperty_SupportsObservableObjectExBaseClass()
    {
        var model = new ObservableObjectExModel();
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        model.Value = 42;

        Assert.AreEqual(42, model.Value);
        CollectionAssert.Contains(changes, nameof(ObservableObjectExModel.Value));
    }

    [TestMethod]
    public void ObservableProperty_CancelChangingRaisesPropertyChanged()
    {
        var model = new TestModel { Name = "Steve" };
        model.CancelNameChanging = true;
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        model.Name = "Alice";

        Assert.AreEqual("Steve", model.Name);
        CollectionAssert.AreEqual(new[] { nameof(TestModel.Name) }, changes);
    }

    [TestMethod]
    public void RelayCommand_ExecutesMethodAndHonorsCanExecute()
    {
        var model = new TestModel();
        var command = model.SaveCommand;
        var canExecuteChangedCount = 0;
        command.CanExecuteChanged += (_, _) => canExecuteChangedCount++;

        Assert.IsFalse(command.CanExecute(null));
        model.Name = "Alice";
        Assert.IsTrue(command.CanExecute(null));
        Assert.AreEqual(1, canExecuteChangedCount);

        command.Execute(null);

        Assert.AreEqual(1, model.SaveCount);
        model.Name = string.Empty;
        Assert.IsFalse(command.CanExecute(null));
        Assert.AreEqual(2, canExecuteChangedCount);
    }

    [TestMethod]
    public void RelayCommand_ChangingPropertyBeforeAccessingCommandDoesNotThrow()
    {
        var model = new TestModel();

        // 在首次访问 SaveCommand 前触发依赖属性变更, 不应因懒加载命令字段为 null 抛出 NullReferenceException
        model.Name = "Alice";

        Assert.IsTrue(model.SaveCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task RelayCommand_WithParameterAndCanExecuteAndAsyncCommandWork()
    {
        var model = new TestModel();
        var selectChangedCount = 0;
        var asyncChangedCount = 0;
        model.SelectWithCanExecuteCommand.CanExecuteChanged += (_, _) => selectChangedCount++;
        model.LoadCommand.CanExecuteChanged += (_, _) => asyncChangedCount++;

        Assert.IsFalse(model.SelectWithCanExecuteCommand.CanExecute(7));
        Assert.IsFalse(model.LoadCommand.CanExecute(null));

        model.Name = "Alice";

        Assert.IsTrue(model.SelectWithCanExecuteCommand.CanExecute(7));
        Assert.IsTrue(model.LoadCommand.CanExecute(null));
        Assert.AreEqual(1, selectChangedCount);
        Assert.AreEqual(1, asyncChangedCount);

        model.SelectWithCanExecuteCommand.Execute(7);
        Assert.AreEqual(7, model.SelectedValue);

        await model.LoadCommand.ExecuteAsync(null);
        Assert.AreEqual(1, model.AsyncLoadCount);

        await model.LoadWithArgCommand.ExecuteAsync("hello");
        Assert.AreEqual("hello", model.LastAsyncArg);
    }

    [TestMethod]
    public void GenericViewModel_FodyWeavingAndNotificationsWork()
    {
        var model = new GenericTestModel<int> { Item = 10 };
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        Assert.AreEqual(10, model.Item);
        Assert.AreEqual("10", model.ItemTextCache);
        Assert.AreEqual("v=10", model.ItemOaph);

        model.Item = 25;

        Assert.AreEqual(25, model.Item);
        Assert.AreEqual("25", model.ItemTextCache);
        Assert.AreEqual("v=25", model.ItemOaph);
        CollectionAssert.Contains(changes, nameof(GenericTestModel<int>.Item));
        CollectionAssert.Contains(changes, nameof(GenericTestModel<int>.ItemTextCache));
        CollectionAssert.Contains(changes, nameof(GenericTestModel<int>.ItemOaph));
    }

    [TestMethod]
    public void MultipleNotifyPropertyChangedFor_RaisesChangeForAllTargets()
    {
        var model = new MultipleForTestModel();
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        model.Source = "abc";

        CollectionAssert.Contains(changes, nameof(MultipleForTestModel.Source));
        CollectionAssert.Contains(changes, nameof(MultipleForTestModel.TargetA));
        CollectionAssert.Contains(changes, nameof(MultipleForTestModel.TargetB));
    }

    [TestMethod]
    public void DerivedViewModel_ObservesBaseClassPropertyChanges()
    {
        var model = new DerivedObservingBaseModel();
        var changes = new List<string?>();
        var canExecuteChanged = 0;
        var directChangedA = 0;
        var directChangedB = 0;
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        model.RunOnBaseCommand.CanExecuteChanged += (_, _) => canExecuteChanged++;
        model.DirectBaseActionACommand.CanExecuteChanged += (_, _) => directChangedA++;
        model.DirectBaseActionBCommand.CanExecuteChanged += (_, _) => directChangedB++;

        Assert.IsFalse(model.HasBaseTitle);
        Assert.IsFalse(model.RunOnBaseCommand.CanExecute(null));
        Assert.IsFalse(model.DirectBaseActionACommand.CanExecute(null));
        Assert.IsFalse(model.DirectBaseActionBCommand.CanExecute(null));

        model.BaseTitle = "Hello";
        model.BaseFlag = true;

        Assert.IsTrue(model.HasBaseTitle);
        Assert.IsTrue(model.RunOnBaseCommand.CanExecute(null));
        Assert.IsTrue(model.DirectBaseActionACommand.CanExecute(null));
        Assert.IsTrue(model.DirectBaseActionBCommand.CanExecute(null));
        Assert.AreEqual(1, canExecuteChanged);
        Assert.AreEqual(1, directChangedA);
        Assert.AreEqual(1, directChangedB);
        CollectionAssert.Contains(changes, nameof(DerivedObservingBaseModel.HasBaseTitle));
    }

    [TestMethod]
    public void NestedViewModel_WorksEndToEnd()
    {
        var model = new OuterContainer.NestedViewModel();
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        model.Count = 3;

        Assert.AreEqual(3, model.Count);
        CollectionAssert.Contains(changes, nameof(OuterContainer.NestedViewModel.Count));
    }

    [TestMethod]
    public void PlainNonWovenObservableObject_DoesNotBreakFodyWeaving_AndEmitsNoHelperFieldsOrNestedTypes()
    {
        var plain = new PlainNonWovenObservableObject { RawValue = 123 };
        Assert.AreEqual(123, plain.RawValue);

        var declaredFields = typeof(PlainNonWovenObservableObject).GetFields(
            BindingFlags.Instance
                | BindingFlags.NonPublic
                | BindingFlags.Public
                | BindingFlags.DeclaredOnly
        );
        Assert.HasCount(1, declaredFields);
        Assert.AreEqual("<RawValue>k__BackingField", declaredFields[0].Name);

        var nestedTypes = typeof(PlainNonWovenObservableObject).GetNestedTypes(
            BindingFlags.Public | BindingFlags.NonPublic
        );
        Assert.IsEmpty(nestedTypes);
    }

    [TestMethod]
    public void RelayCommand_CanExecuteTargetingNotifyPropertyChangedForPropertyWorks()
    {
        var model = new TestModel();
        var changedCount = 0;
        model.SaveLongNameCommand.CanExecuteChanged += (_, _) => changedCount++;

        Assert.IsFalse(model.SaveLongNameCommand.CanExecute(null));
        model.Name = "Alice";

        Assert.IsTrue(model.SaveLongNameCommand.CanExecute(null));
        Assert.AreEqual(1, changedCount);
    }

    [TestMethod]
    public void DerivedViewModel_BaseBroadcastEmptyPropertyNameNotifiesDerivedAndCommands()
    {
        var model = new DerivedObservingBaseModel();
        var changes = new List<string?>();
        var canExecuteChanged = 0;
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        model.RunOnBaseCommand.CanExecuteChanged += (_, _) => canExecuteChanged++;

        model.RaiseAllChanged();

        CollectionAssert.Contains(changes, nameof(DerivedObservingBaseModel.HasBaseTitle));
        Assert.AreEqual(1, canExecuteChanged);
    }

    [TestMethod]
    public void NestedViewModelInsideGenericOuter_WorksEndToEnd()
    {
        var model = new GenericOuterContainer<string>.InnerObservableModel { Payload = "ok" };
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        model.Payload = "updated";

        Assert.AreEqual("updated", model.Payload);
        Assert.AreEqual("updated!", model.PayloadCache);
        CollectionAssert.Contains(
            changes,
            nameof(GenericOuterContainer<string>.InnerObservableModel.Payload)
        );
        CollectionAssert.Contains(
            changes,
            nameof(GenericOuterContainer<string>.InnerObservableModel.PayloadCache)
        );
    }

    [TestMethod]
    public void ObservableAsProperty_PreservesLiteralThisAndOuterMemberAccess()
    {
        var model = new TestModel();
        model.Name = "world";

        Assert.AreEqual("this:world", model.ThisLiteralOaph);
    }

    [TestMethod]
    public void RelayCommand_WithParameterPassesValueToMethod()
    {
        var model = new TestModel();

        Assert.IsTrue(model.SelectCommand.CanExecute(42));
        model.SelectCommand.Execute(42);

        Assert.AreEqual(42, model.SelectedValue);
    }

    [TestMethod]
    public void NotifyPropertyChangeFrom_RaisesChangeForDerivedProperty()
    {
        var model = new TestModel();
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        model.Name = "Alice";

        CollectionAssert.Contains(changes, nameof(TestModel.IsNameValid));
        Assert.IsTrue(model.IsNameValid);
    }

    [TestMethod]
    public void NotifyPropertyChangedFor_RaisesChangeForDerivedProperty()
    {
        var model = new TestModel();
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        model.Name = "Alice";

        CollectionAssert.Contains(changes, nameof(TestModel.IsNameLengthValid));
        Assert.IsTrue(model.IsNameLengthValid);
    }

    [TestMethod]
    public void NotifyPropertyChangeFrom_WithCacheEnableUsesInitialAndUpdatedValue()
    {
        var model = new TestModel();
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        Assert.IsFalse(model.IsNameValidCacheEnable);
        model.Name = "Alice";

        Assert.IsTrue(model.IsNameValidCacheEnable);
        CollectionAssert.Contains(changes, nameof(TestModel.IsNameValidCacheEnable));
    }

    [TestMethod]
    public void NotifyPropertyChangeFrom_WithCacheOnFirstChangeUsesInitialAndUpdatedValue()
    {
        var model = new TestModel();
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        Assert.IsFalse(model.IsNameValidCacheOnFirstChange);
        model.Name = "Alice";

        Assert.IsTrue(model.IsNameValidCacheOnFirstChange);
        CollectionAssert.Contains(changes, nameof(TestModel.IsNameValidCacheOnFirstChange));
    }

    [TestMethod]
    public void ObservableAsProperty_TracksObservableValue()
    {
        var model = new TestModel();
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        Assert.AreEqual(string.Empty, model.UpperName);
        model.Name = "Alice";

        Assert.AreEqual("ALICE", model.UpperName);
        CollectionAssert.Contains(changes, nameof(TestModel.UpperName));
    }

    [TestMethod]
    public void NotifyPropertyChangeFrom_DiamondCachedDependency_UpdatesInTopologicalOrderOnce()
    {
        var model = new DiamondCachedViewModel();
        Assert.AreEqual(1, model.A);
        Assert.AreEqual(10, model.B);
        Assert.AreEqual(11, model.C);

        var changingEvents = new List<string?>();
        var changedSnapshots = new List<(string? Property, int ObservedC)>();
        model.PropertyChanging += (_, e) => changingEvents.Add(e.PropertyName);
        model.PropertyChanged += (_, e) => changedSnapshots.Add((e.PropertyName, model.C));

        model.A = 2;

        Assert.AreEqual(20, model.B);
        Assert.AreEqual(22, model.C);
        CollectionAssert.AreEqual(
            new[]
            {
                nameof(DiamondCachedViewModel.A),
                nameof(DiamondCachedViewModel.B),
                nameof(DiamondCachedViewModel.C),
            },
            changingEvents
        );
        Assert.HasCount(3, changedSnapshots);
        Assert.AreEqual((nameof(DiamondCachedViewModel.A), 11), changedSnapshots[0]);
        Assert.AreEqual((nameof(DiamondCachedViewModel.B), 11), changedSnapshots[1]);
        Assert.AreEqual((nameof(DiamondCachedViewModel.C), 22), changedSnapshots[2]);
    }

    [TestMethod]
    public void ObservableProperty_BackingFieldAttributesAndNotSerializedFlag_ArePreservedByFody()
    {
        var field = typeof(FieldAttributeTestModel).GetField(
            "<SecretToken>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic
        );
        Assert.IsNotNull(field);
#pragma warning disable SYSLIB0050
        Assert.IsTrue(
            (field.Attributes & FieldAttributes.NotSerialized) != 0,
            "Expected FieldAttributes.NotSerialized to be preserved on <SecretToken>k__BackingField."
        );
#pragma warning restore SYSLIB0050

        var marker = field.GetCustomAttribute<CustomFieldMarkerAttribute>();
        Assert.IsNotNull(marker);
        Assert.AreEqual("token-tag", marker.Tag);
        Assert.AreEqual(7, marker.Priority);
        Assert.AreEqual(typeof(IDisposable), marker.ExternalType);
    }

    [TestMethod]
    public void ObservableAsProperty_SupportsGenericToPropertyParenthesesCommentsAndBlockGetter()
    {
        var model = new AdvancedOaphAndCommandViewModel { Keyword = "  hello  " };
        Assert.AreEqual("HELLO", model.TrimmedUpperOaph);
        Assert.AreEqual(5, model.LengthBlockOaph);

        model.Keyword = "  mvvm ";
        Assert.AreEqual("MVVM", model.TrimmedUpperOaph);
        Assert.AreEqual(4, model.LengthBlockOaph);
    }

    [TestMethod]
    public async Task RelayCommand_SupportsCancellationTokenCancelCommandOptionsAndMethodCanExecute()
    {
        var model = new AdvancedOaphAndCommandViewModel();
        var methodCanExecuteChangedCount = 0;
        var argCanExecuteChangedCount = 0;
        model.ExecuteWithMethodCanExecuteCommand.CanExecuteChanged += (_, _) =>
            methodCanExecuteChangedCount++;
        model.ApplyNumberCommand.CanExecuteChanged += (_, _) => argCanExecuteChangedCount++;

        Assert.IsFalse(model.ExecuteWithMethodCanExecuteCommand.CanExecute(null));
        Assert.IsFalse(model.ApplyNumberCommand.CanExecute(5));

        model.AllowAction = true;
        Assert.AreEqual(1, methodCanExecuteChangedCount);
        Assert.AreEqual(1, argCanExecuteChangedCount);
        Assert.IsTrue(model.ExecuteWithMethodCanExecuteCommand.CanExecute(null));
        Assert.IsTrue(model.ApplyNumberCommand.CanExecute(5));
        Assert.IsFalse(model.ApplyNumberCommand.CanExecute(-1));

        model.ExecuteWithMethodCanExecuteCommand.Execute(null);
        Assert.AreEqual(1, model.SyncExecutedCount);

        model.ApplyNumberCommand.Execute(12);
        Assert.AreEqual(12, model.LastNumber);

        // 验证带 CancellationToken 与 IncludeCancelCommand 的异步命令可被生成的 CancelCommand 取消
        var started = new TaskCompletionSource();
        model.DelayStartedSignal = started;
        var runningTask = model.CancellableWorkCommand.ExecuteAsync("job-1");
        await started.Task;
        Assert.IsTrue(model.CancellableWorkCancelCommand.CanExecute(null));
        model.CancellableWorkCancelCommand.Execute(null);
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () => await runningTask);
        Assert.IsTrue(model.WasWorkCancelled);
        Assert.AreEqual("job-1", model.LastWorkTag);

        // 验证 AllowConcurrentExecutions = true 允许并发重入执行 (使用独立信号门控区分两次调用, 避免 AsyncRelayCommand 自动取消前一次调用的 token)
        var firstEntered = new TaskCompletionSource();
        var secondEntered = new TaskCompletionSource();
        var releaseGate = new TaskCompletionSource();
        model.ConcurrentFirstEntered = firstEntered;
        model.ConcurrentSecondEntered = secondEntered;
        model.ConcurrentGate = releaseGate;
        var firstConcurrent = model.ConcurrentWorkCommand.ExecuteAsync(null);
        await firstEntered.Task;
        Assert.IsTrue(model.ConcurrentWorkCommand.CanExecute(null));
        var secondConcurrent = model.ConcurrentWorkCommand.ExecuteAsync(null);
        await secondEntered.Task;
        Assert.AreEqual(2, model.MaxObservedConcurrency);
        releaseGate.SetResult();
        await Task.WhenAll(firstConcurrent, secondConcurrent);
        Assert.AreEqual(2, model.ConcurrentCompletedCount);
    }

    [TestMethod]
    public void ObservableHelper_ConcurrentFirstAccess_InitializesHelperAndCacheOnce()
    {
        var model = new ConcurrentInitViewModel();
        const int threadCount = 16;
        using var startGate = new ManualResetEventSlim(false);
        var values = new int[threadCount];
        var commands = new IRelayCommand[threadCount];

        var tasks = Enumerable
            .Range(0, threadCount)
            .Select(index =>
                Task.Run(() =>
                {
                    startGate.Wait();
                    values[index] = model.ComputedValue;
                    commands[index] = model.PingCommand;
                })
            )
            .ToArray();

        startGate.Set();
        Task.WaitAll(tasks);

        Assert.AreEqual(1, model.ComputeInvocationCount);
        Assert.IsTrue(values.All(static value => value == 42));
        Assert.IsTrue(commands.All(cmd => ReferenceEquals(cmd, commands[0])));
    }

    [TestMethod]
    public async Task RelayCommand_StaticMethodsAcrossAccessibilitiesAndCanExecuteModes_GenerateBindableInstanceProperties()
    {
        StaticRelayCommandViewModel.ResetState();
        var vmA = new StaticRelayCommandViewModel();
        var vmB = new StaticRelayCommandViewModel();

        // 验证生成的命令属性均为非静态 public 实例属性, 且多实例持有各自独立的命令实例
        foreach (
            var propName in new[]
            {
                nameof(StaticRelayCommandViewModel.PrivatePingCommand),
                nameof(StaticRelayCommandViewModel.ProtectedAddCommand),
                nameof(StaticRelayCommandViewModel.InternalFormatCommand),
                nameof(StaticRelayCommandViewModel.PublicGuardedByPropertyCommand),
                nameof(StaticRelayCommandViewModel.ProtectedInternalGuardedByInstanceMethodCommand),
                nameof(StaticRelayCommandViewModel.PrivateProtectedCancellableCommand),
                nameof(StaticRelayCommandViewModel.PrivateProtectedCancellableCancelCommand),
            }
        )
        {
            var prop = typeof(StaticRelayCommandViewModel).GetProperty(
                propName,
                BindingFlags.Public | BindingFlags.Instance
            );
            Assert.IsNotNull(prop, $"Expected non-static public property '{propName}'.");
            Assert.IsFalse(prop.GetMethod!.IsStatic);
        }
        Assert.AreNotSame(vmA.PrivatePingCommand, vmB.PrivatePingCommand);

        // 1. private static 无参同步方法
        vmA.PrivatePingCommand.Execute(null);
        Assert.AreEqual(1, StaticRelayCommandViewModel.PingCount);

        // 2. protected static 带参同步方法 + private static 带参 CanExecute 方法
        Assert.IsFalse(vmA.ProtectedAddCommand.CanExecute(-1));
        Assert.IsTrue(vmA.ProtectedAddCommand.CanExecute(5));
        vmA.ProtectedAddCommand.Execute(5);
        Assert.AreEqual(5, StaticRelayCommandViewModel.AccumulatedSum);

        // 3. internal static 带引用类型参数同步方法 + internal static 无参 CanExecute 方法
        StaticRelayCommandViewModel.AllowGlobalFormat = false;
        Assert.IsFalse(vmA.InternalFormatCommand.CanExecute("abc"));
        StaticRelayCommandViewModel.AllowGlobalFormat = true;
        Assert.IsTrue(vmA.InternalFormatCommand.CanExecute("abc"));
        vmA.InternalFormatCommand.Execute("abc");
        Assert.AreEqual("ABC", StaticRelayCommandViewModel.LastFormatted);

        // 4. public static 方法 + 实例可观察属性 CanExecute (验证单实例属性变更仅通知对应实例的命令)
        var vmACanExecuteChanged = 0;
        var vmBCanExecuteChanged = 0;
        vmA.PublicGuardedByPropertyCommand.CanExecuteChanged += (_, _) => vmACanExecuteChanged++;
        vmB.PublicGuardedByPropertyCommand.CanExecuteChanged += (_, _) => vmBCanExecuteChanged++;

        Assert.IsFalse(vmA.PublicGuardedByPropertyCommand.CanExecute(null));
        Assert.IsFalse(vmB.PublicGuardedByPropertyCommand.CanExecute(null));

        vmA.IsInstanceEnabled = true;
        Assert.IsTrue(vmA.PublicGuardedByPropertyCommand.CanExecute(null));
        Assert.IsFalse(vmB.PublicGuardedByPropertyCommand.CanExecute(null));
        Assert.AreEqual(1, vmACanExecuteChanged);
        Assert.AreEqual(0, vmBCanExecuteChanged);

        // 5. protected internal static 方法 + 实例 CanExecute 方法 + [NotifyCanExecuteChangedFor]
        var instanceMethodGuardChanged = 0;
        vmA.ProtectedInternalGuardedByInstanceMethodCommand.CanExecuteChanged += (_, _) =>
            instanceMethodGuardChanged++;
        Assert.IsFalse(vmA.ProtectedInternalGuardedByInstanceMethodCommand.CanExecute(3));
        vmA.MinimumThreshold = 2;
        Assert.AreEqual(1, instanceMethodGuardChanged);
        Assert.IsTrue(vmA.ProtectedInternalGuardedByInstanceMethodCommand.CanExecute(3));
        vmA.ProtectedInternalGuardedByInstanceMethodCommand.Execute(3);
        Assert.AreEqual(3, StaticRelayCommandViewModel.LastThresholdValue);

        // 6. private protected static 异步带参 + CancellationToken + IncludeCancelCommand
        var started = new TaskCompletionSource();
        StaticRelayCommandViewModel.AsyncStartedSignal = started;
        var taskA = vmA.PrivateProtectedCancellableCommand.ExecuteAsync("job-static");
        await started.Task;

        // vmA 正在执行时, vmB 的同名命令实例不受影响
        Assert.IsTrue(vmA.PrivateProtectedCancellableCancelCommand.CanExecute(null));
        Assert.IsTrue(vmB.PrivateProtectedCancellableCommand.CanExecute("other"));

        vmA.PrivateProtectedCancellableCancelCommand.Execute(null);
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () => await taskA);
        Assert.AreEqual("job-static", StaticRelayCommandViewModel.LastAsyncJobTag);
        Assert.IsTrue(StaticRelayCommandViewModel.WasAsyncCancelled);
    }
}

public partial class DerivedTestModel : AbstractViewModel
{
    [ObservableProperty]
    public int Value { get; set; }
}

public abstract partial class AbstractViewModel : ObservableObject;

public partial class ObservableObjectExModel : ObservableObjectEx
{
    [ObservableProperty]
    public int Value { get; set; }
}

public partial class TestModel : ObservableObject
{
    public TestModel()
    {
        return;
    }

    public bool CancelNameChanging { get; set; } = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNameLengthValid))]
    public string Name { get; set; } = string.Empty;

    partial void OnNameChanging(string oldValue, string newValue, ref bool cancel)
    {
        cancel = CancelNameChanging;
    }

    [NotifyPropertyChangeFrom(nameof(Name))]
    public bool IsNameValid => string.IsNullOrWhiteSpace(Name) is false;

    public bool IsNameLengthValid => Name.Length >= 3;

    [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(Name))]
    public bool IsNameValidCacheEnable => string.IsNullOrWhiteSpace(Name) is false;

    [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.OnFirstChange, nameof(Name))]
    public bool IsNameValidCacheOnFirstChange => string.IsNullOrWhiteSpace(Name) is false;

    [ObservableAsProperty]
    public string UpperName =>
        this.WhenAnyValue(x => x.Name)
            .Select(x => x.ToUpperInvariant())
            .ToProperty(this, nameof(UpperName))
            .Value;

    private string FormatWithPrefix(string value) => "this:" + value;

    [ObservableAsProperty]
    public string ThisLiteralOaph =>
        this.WhenAnyValue(x => x.Name)
            .Select(x => FormatWithPrefix(x))
            .ToProperty(this, nameof(ThisLiteralOaph))
            .Value;

    public int SaveCount { get; private set; }

    [RelayCommand(CanExecute = nameof(IsNameValid))]
    private void Save() => SaveCount++;

    [RelayCommand(CanExecute = nameof(IsNameLengthValid))]
    private void SaveLongName() => SaveCount++;

    public int SelectedValue { get; private set; }

    [RelayCommand]
    private void Select(int value) => SelectedValue = value;

    [RelayCommand(CanExecute = nameof(IsNameValid))]
    private void SelectWithCanExecute(int value) => SelectedValue = value;

    public int AsyncLoadCount { get; private set; }

    [RelayCommand(CanExecute = nameof(IsNameValid))]
    private Task LoadAsync()
    {
        AsyncLoadCount++;
        return Task.CompletedTask;
    }

    public string? LastAsyncArg { get; private set; }

    [RelayCommand(CanExecute = nameof(IsNameValid))]
    private Task LoadWithArgAsync(string arg)
    {
        LastAsyncArg = arg;
        return Task.CompletedTask;
    }
}

public partial class GenericTestModel<T> : ObservableObject
{
    [ObservableProperty]
    public T Item { get; set; } = default!;

    [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(Item))]
    public string ItemTextCache => Item?.ToString() ?? string.Empty;

    [ObservableAsProperty]
    public string ItemOaph =>
        this.WhenAnyValue(x => x.Item)
            .Select(x => $"v={x}")
            .ToProperty(this, nameof(ItemOaph))
            .Value;
}

public partial class MultipleForTestModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetA))]
    [NotifyPropertyChangedFor(nameof(TargetB))]
    public string Source { get; set; } = string.Empty;

    public int TargetA => Source.Length;

    public bool TargetB => Source.Length > 0;
}

public partial class BaseObservableViewModel : ObservableObject
{
    [ObservableProperty]
    public string BaseTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public bool BaseFlag { get; set; }

    public void RaiseAllChanged() => OnPropertyChanged(string.Empty);
}

public partial class DerivedObservingBaseModel : BaseObservableViewModel
{
    [NotifyPropertyChangeFrom(nameof(BaseTitle))]
    public bool HasBaseTitle => string.IsNullOrEmpty(BaseTitle) is false;

    [RelayCommand(CanExecute = nameof(HasBaseTitle))]
    private void RunOnBase() { }

    [RelayCommand(CanExecute = nameof(BaseFlag))]
    private void DirectBaseActionA() { }

    [RelayCommand(CanExecute = nameof(BaseFlag))]
    private void DirectBaseActionB() { }
}

public partial class OuterContainer
{
    public partial class NestedViewModel : ObservableObject
    {
        [ObservableProperty]
        public int Count { get; set; }
    }
}

public partial class GenericOuterContainer<T>
{
    public partial class InnerObservableModel : ObservableObject
    {
        [ObservableProperty]
        public T Payload { get; set; } = default!;

        [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(Payload))]
        public string PayloadCache => $"{Payload}!";
    }
}

// 不含任何源生成特性的普通 ObservableObject 子类, 验证 Fody 会安全跳过
public partial class PlainNonWovenObservableObject : ObservableObject
{
    public int RawValue { get; set; }
}

// 故意将依赖下游的 C 声明在中间节点 B 之前, 验证菱形依赖拓扑排序与去重
public partial class DiamondCachedViewModel : ObservableObject
{
    [ObservableProperty]
    public int A { get; set; } = 1;

    [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(A), nameof(B))]
    public int C => A + B;

    [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(A))]
    public int B => A * 10;
}

[AttributeUsage(AttributeTargets.Field)]
public sealed class CustomFieldMarkerAttribute(string tag) : Attribute
{
    public string Tag { get; } = tag;
    public int Priority { get; set; }
    public Type? ExternalType { get; set; }
}

public partial class FieldAttributeTestModel : ObservableObject
{
#pragma warning disable SYSLIB0050
    [ObservableProperty]
    [field: NonSerialized]
    [field: CustomFieldMarker("token-tag", Priority = 7, ExternalType = typeof(IDisposable))]
    public string SecretToken { get; set; } = string.Empty;
#pragma warning restore SYSLIB0050
}

public partial class ConcurrentInitViewModel : ObservableObject
{
    private int _computeInvocationCount;

    public int ComputeInvocationCount => Volatile.Read(ref _computeInvocationCount);

    [ObservableProperty]
    public int Seed { get; set; } = 21;

    private int ComputeSlow()
    {
        Interlocked.Increment(ref _computeInvocationCount);
        Thread.Sleep(20);
        return Seed * 2;
    }

    [NotifyPropertyChangeFrom(NotifyPropertyChangeFromCacheMode.Enable, nameof(Seed))]
    public int ComputedValue => ComputeSlow();

    [RelayCommand]
    private void Ping() { }
}

public partial class AdvancedOaphAndCommandViewModel : ObservableObject
{
    [ObservableProperty]
    public string Keyword { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(
        nameof(ExecuteWithMethodCanExecuteCommand),
        nameof(ApplyNumberCommand)
    )]
    public bool AllowAction { get; set; }

    [ObservableAsProperty]
    public string TrimmedUpperOaph =>
        (
            this.WhenAnyValue(x => x.Keyword)
                .Select(static x => x.Trim().ToUpperInvariant())
                .ToProperty<AdvancedOaphAndCommandViewModel, string>(this, nameof(TrimmedUpperOaph))
        ).Value!; // 尾随注释与括号 + 显式泛型参数

    [ObservableAsProperty]
    public int LengthBlockOaph
    {
        get
        {
            return this.WhenAnyValue(x => x.Keyword)
                .Select(static x => x.Trim().Length)
                .ToProperty(this, nameof(LengthBlockOaph))
                .Value;
        }
    }

    public int SyncExecutedCount { get; private set; }
    public int LastNumber { get; private set; }
    public string? LastWorkTag { get; private set; }
    public bool WasWorkCancelled { get; private set; }
    public TaskCompletionSource? DelayStartedSignal { get; set; }
    public TaskCompletionSource? ConcurrentFirstEntered { get; set; }
    public TaskCompletionSource? ConcurrentSecondEntered { get; set; }
    public TaskCompletionSource? ConcurrentGate { get; set; }
    private int _activeConcurrency;
    private int _maxObservedConcurrency;
    private int _concurrentCompletedCount;
    public int MaxObservedConcurrency => Volatile.Read(ref _maxObservedConcurrency);
    public int ConcurrentCompletedCount => Volatile.Read(ref _concurrentCompletedCount);

    private bool CanExecuteSync() => AllowAction;

    private bool CanApplyNumber(int value) => AllowAction && value > 0;

    [RelayCommand(CanExecute = nameof(CanExecuteSync))]
    private void ExecuteWithMethodCanExecute() => SyncExecutedCount++;

    [RelayCommand(CanExecute = nameof(CanApplyNumber))]
    private void ApplyNumber(int value) => LastNumber = value;

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task CancellableWorkAsync(string tag, CancellationToken cancellationToken)
    {
        LastWorkTag = tag;
        DelayStartedSignal?.TrySetResult();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            WasWorkCancelled = true;
            throw;
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true, FlowExceptionsToTaskScheduler = true)]
    private async Task ConcurrentWorkAsync()
    {
        var current = Interlocked.Increment(ref _activeConcurrency);
        int snapshot;
        do
        {
            snapshot = Volatile.Read(ref _maxObservedConcurrency);
            if (current <= snapshot)
                break;
        } while (
            Interlocked.CompareExchange(ref _maxObservedConcurrency, current, snapshot) != snapshot
        );

        if (current == 1)
            ConcurrentFirstEntered?.TrySetResult();
        else
            ConcurrentSecondEntered?.TrySetResult();

        try
        {
            if (ConcurrentGate is not null)
                await ConcurrentGate.Task;
            Interlocked.Increment(ref _concurrentCompletedCount);
        }
        finally
        {
            Interlocked.Decrement(ref _activeConcurrency);
        }
    }
}

public partial class StaticRelayCommandViewModel : ObservableObject
{
    public static int PingCount { get; private set; }
    public static int AccumulatedSum { get; private set; }
    public static bool AllowGlobalFormat { get; set; }
    public static string? LastFormatted { get; private set; }
    public static int GuardedRunCount { get; private set; }
    public static int LastThresholdValue { get; private set; }
    public static string? LastAsyncJobTag { get; private set; }
    public static bool WasAsyncCancelled { get; private set; }
    public static TaskCompletionSource? AsyncStartedSignal { get; set; }

    public static void ResetState()
    {
        PingCount = 0;
        AccumulatedSum = 0;
        AllowGlobalFormat = false;
        LastFormatted = null;
        GuardedRunCount = 0;
        LastThresholdValue = 0;
        LastAsyncJobTag = null;
        WasAsyncCancelled = false;
        AsyncStartedSignal = null;
    }

    [ObservableProperty]
    public bool IsInstanceEnabled { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ProtectedInternalGuardedByInstanceMethodCommand))]
    public int MinimumThreshold { get; set; } = 10;

    private static bool CanAddPositive(int value) => value > 0;

    internal static bool CanFormatGlobal() => AllowGlobalFormat;

    private bool MeetsInstanceThreshold(int candidate) => candidate >= MinimumThreshold;

    [RelayCommand]
    private static void PrivatePing() => PingCount++;

    [RelayCommand(CanExecute = nameof(CanAddPositive))]
    protected static void ProtectedAdd(int delta) => AccumulatedSum += delta;

    [RelayCommand(CanExecute = nameof(CanFormatGlobal))]
    internal static void InternalFormat(string text) => LastFormatted = text.ToUpperInvariant();

    [RelayCommand(CanExecute = nameof(IsInstanceEnabled))]
    public static void PublicGuardedByProperty() => GuardedRunCount++;

    [RelayCommand(CanExecute = nameof(MeetsInstanceThreshold))]
    protected internal static void ProtectedInternalGuardedByInstanceMethod(int value) =>
        LastThresholdValue = value;

    [RelayCommand(IncludeCancelCommand = true)]
    private protected static async Task PrivateProtectedCancellableAsync(
        string tag,
        CancellationToken cancellationToken
    )
    {
        LastAsyncJobTag = tag;
        AsyncStartedSignal?.TrySetResult();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            WasAsyncCancelled = true;
            throw;
        }
    }
}
