using EqLog.Application.Sessions;
using EqLog.Overlay.Mvvm;

namespace EqLog.Overlay.ViewModels;

public sealed class SpellDamageEffectChoice(SpellEffectDefinition definition, Func<bool> canSelect,
    Action changed, Action rejected) : ObservableObject
{
    private bool _isSelected;
    private string _secondsText = definition.Name == SpellDamageHistory.RizlonaEffect.Name ? "6" : "";

    public string Name { get; } = definition.Name;
    public string Evidence { get; } = definition.Received;
    public bool IsFixedWindow { get; } = definition.Name == SpellDamageHistory.RizlonaEffect.Name;

    public bool CanSelect
    {
        get
        {
            return _isSelected || canSelect();
        }
    }

    public bool IsSelected
    {
        get
        {
            return _isSelected;
        }
        set
        {
            if (value && !_isSelected && !canSelect())
            {
                rejected();
                OnPropertyChanged();
                return;
            }
            if (SetProperty(ref _isSelected, value))
            {
                changed();
            }
        }
    }

    public string SecondsText
    {
        get
        {
            return _secondsText;
        }
        set
        {
            if (!IsFixedWindow && SetProperty(ref _secondsText, value))
            {
                changed();
            }
        }
    }

    internal void NotifyLimit()
    {
        OnPropertyChanged(nameof(CanSelect));
    }
}
