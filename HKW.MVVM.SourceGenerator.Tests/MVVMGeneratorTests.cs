using System.CodeDom.Compiler;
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
            "$Name",
            BindingFlags.Instance | BindingFlags.NonPublic
        );
        Assert.IsNotNull(field);

        var generatedCode = field.GetCustomAttribute<GeneratedCodeAttribute>();
        Assert.IsNotNull(generatedCode);
        Assert.AreEqual("HKW.MVVM.SourceGenerator", generatedCode.Tool);
        Assert.AreEqual(
            typeof(NotifyPropertyChangeFromAttribute).Assembly.GetName().Version?.ToString(),
            generatedCode.Version
        );

        var debuggerBrowsable = field.GetCustomAttribute<DebuggerBrowsableAttribute>();
        Assert.IsNotNull(debuggerBrowsable);
        Assert.AreEqual(DebuggerBrowsableState.Never, debuggerBrowsable.State);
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

        Assert.IsFalse(command.CanExecute(null));
        model.Name = "Alice";
        Assert.IsTrue(command.CanExecute(null));

        command.Execute(null);

        Assert.AreEqual(1, model.SaveCount);
        model.Name = string.Empty;
        Assert.IsFalse(command.CanExecute(null));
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
        CollectionAssert.Contains(changes, nameof(TestModel.IsNameValidCacheEnable));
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

    public int SaveCount { get; private set; }

    [RelayCommand(CanExecute = nameof(IsNameValid))]
    private void Save() => SaveCount++;

    public int SelectedValue { get; private set; }

    [RelayCommand]
    private void Select(int value) => SelectedValue = value;
}
