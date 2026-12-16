using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AppFramework.UI.Controls;

/// <summary>仪表指令集目录节点（分组或单条指令）。</summary>
public abstract class InstrumentCatalogNode : INotifyPropertyChanged
{
    private bool _isExpanded = true;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>指令目录分组：对应手册中的命令子系统/层级。</summary>
public sealed class InstrumentCatalogGroup : InstrumentCatalogNode
{
    public InstrumentCatalogGroup(
        string title,
        string description,
        IEnumerable<InstrumentCatalogNode> children)
    {
        Title = title ?? throw new ArgumentNullException(nameof(title));
        Description = description ?? string.Empty;
        Children = new ObservableCollection<InstrumentCatalogNode>(
            children ?? throw new ArgumentNullException(nameof(children)));
        CommandCount = Children.Sum(CountCommands);
    }

    public string Title { get; }

    public string Description { get; }

    public ObservableCollection<InstrumentCatalogNode> Children { get; }

    public int CommandCount { get; }

    private static int CountCommands(InstrumentCatalogNode node)
        => node switch
        {
            InstrumentCommandItem => 1,
            InstrumentCatalogGroup group => group.CommandCount,
            _ => 0
        };
}

/// <summary>单条指令：完整写法 + 说明。</summary>
public sealed class InstrumentCommandItem : InstrumentCatalogNode
{
    public InstrumentCommandItem(string command, string description)
    {
        Command = command ?? throw new ArgumentNullException(nameof(command));
        Description = description ?? string.Empty;
    }

    public string Command { get; }

    public string Description { get; }
}

/// <summary>构造仪表指令目录的便捷工厂。</summary>
public static class InstrumentCatalog
{
    public static InstrumentCatalogGroup Group(
        string title,
        string description,
        params InstrumentCatalogNode[] children)
        => new(title, description, children);

    public static InstrumentCommandItem Command(string command, string description)
        => new(command, description);

    public static int CountCommands(IEnumerable<InstrumentCatalogNode> nodes)
        => nodes.Sum(node => node switch
        {
            InstrumentCommandItem => 1,
            InstrumentCatalogGroup group => group.CommandCount,
            _ => 0
        });
}
