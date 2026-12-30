using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;

namespace Tmn
{
    /// <summary>A check box that treats a press from a screen reader like any other press. The ordinary one only changes its looks.</summary>
    public sealed class SwitchBox : CheckBox
    {
        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        private sealed class Peer : CheckBoxAutomationPeer, IToggleProvider
        {
            public Peer(SwitchBox b) : base(b) { }
            void IToggleProvider.Toggle()
            {
                if (!IsEnabled()) throw new System.Windows.Automation.ElementNotEnabledException();
                ((SwitchBox)Owner).OnClick();
            }
        }
    }
}
