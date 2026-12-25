using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace CacheCleaner.Presentation;

/// <summary>
/// 支持批量添加的 ObservableCollection：一次 AddRange 只发一轮变更通知，
/// 扫描出几百上千行时不会逐行触发界面重排。
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    private bool _suppressing;

    public RangeObservableCollection() { }

    public RangeObservableCollection(IEnumerable<T> collection) : base(collection) { }

    public void AddRange(IEnumerable<T> items)
    {
        var batch = items.ToList();
        if (batch.Count == 0) return;
        _suppressing = true;
        try
        {
            foreach (var item in batch) Items.Add(item);
        }
        finally
        {
            _suppressing = false;
        }
        OnCountChanged();
        OnIndexerChanged();
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    public void ReplaceAll(IEnumerable<T> items)
    {
        var batch = items.ToList();
        _suppressing = true;
        try
        {
            Items.Clear();
            foreach (var item in batch) Items.Add(item);
        }
        finally
        {
            _suppressing = false;
        }
        OnCountChanged();
        OnIndexerChanged();
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        if (_suppressing) return;
        base.OnCollectionChanged(e);
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        if (_suppressing) return;
        base.OnPropertyChanged(e);
    }

    private void OnCountChanged() => OnPropertyChanged(new PropertyChangedEventArgs("Count"));

    private void OnIndexerChanged() => OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
}
