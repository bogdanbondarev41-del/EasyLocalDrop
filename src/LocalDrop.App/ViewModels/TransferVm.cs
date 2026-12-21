using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using LocalDrop.Core;

namespace LocalDrop.App.ViewModels;

public sealed class TransferVm : INotifyPropertyChanged
{
    private string _name = "";
    private string _percentText = "0%";
    private string _metaText = "";
    private double _fraction;

    public TransferVm(string id) => Id = id;

    public string Id { get; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name
    {
        get => _name;
        private set => Set(ref _name, value);
    }

    public string PercentText
    {
        get => _percentText;
        private set => Set(ref _percentText, value);
    }

    public string MetaText
    {
        get => _metaText;
        private set => Set(ref _metaText, value);
    }

    public double Fraction
    {
        get => _fraction;
        private set => Set(ref _fraction, value);
    }

    public void Update(TransferInfo t)
    {
        Name = t.Name;
        var total = Math.Max(0, t.TotalBytes);
        var bytes = Math.Max(0, t.Bytes);
        Fraction = total > 0 ? Math.Clamp((double)bytes / total, 0, 1) : 0;
        PercentText = total > 0 ? Math.Round(Fraction * 100) + "%" : "…";
        var direction = t.Direction == "upload" ? "Телефон → ПК" : "ПК → телефон";
        var text = direction + " · " + UiFormat.Bytes(bytes);
        if (total > 0) text += " из " + UiFormat.Bytes(total);
        if (t.BytesPerSecond > 0)
        {
            text += " · " + UiFormat.Bytes((long)t.BytesPerSecond) + "/с";
            if (total > 0 && bytes < total)
            {
                var eta = (total - bytes) / Math.Max(1.0, t.BytesPerSecond);
                var etaText = UiFormat.Duration(eta);
                if (etaText.Length > 0) text += " · осталось ~" + etaText;
            }
        }
        MetaText = text;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
