using System.Windows.Forms;
using PointerPath.Core.Vehicles;

namespace PointerPath.BricsCAD
{
    /// <summary>
    /// The Vehicle legend dialog (PTLEGEND): pick the vehicle whose legend to place, or tick the
    /// box for every vehicle's, GO. The vehicle and the units are the ones the other dialogs
    /// were left with. See <see cref="VehicleDialog"/> for what it shares with them.
    /// </summary>
    internal sealed class LegendDialog : VehicleDialog
    {
        private readonly CheckBox _every;

        public LegendDialog(TurnPathConventions conventions, string? insunits, UnitsWarning unitsWarning)
            : base("PointerPath - Vehicle legend", "Vehicle legend", conventions, insunits, unitsWarning)
        {
            _every = DialogKit.Check("Every vehicle, in a row");
            _every.Margin = new Padding(0, 2, 3, 0);
            Tips.SetToolTip(_every, "Places the legend of each vehicle above, side by side from the point you pick.");
            Build("Vehicle legend", "Choose the vehicle, then pick where its legend goes: its side view, dimensions and turning figures, as a block.", _every);
        }

        /// <summary>Place every vehicle's legend, not just the one chosen.</summary>
        public bool EveryVehicle => _every.Checked;

        protected override void Save() => PointerPathSettings.RememberDrive(Conventions);
    }
}
