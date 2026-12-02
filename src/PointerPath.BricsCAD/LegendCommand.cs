using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using PointerPath.Core.Drawing;
using PointerPath.Core.Geometry;
using PointerPath.Core.Vehicles;
#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
#else
using Bricscad.ApplicationServices;
using Bricscad.EditorInput;
#endif

namespace PointerPath.BricsCAD
{
    /// <summary>
    /// PTLEGEND places a design vehicle's legend: its side view with the length, front overhang
    /// and wheelbase dimensioned, its name, and the figures its turning paths are drawn from.
    /// Each vehicle's legend is a block, "<vehicle> legend". The first one placed in a drawing
    /// is drawn and made into the block; after that the block is inserted again, so every copy
    /// in the drawing is the same.
    /// </summary>
    internal static class LegendCommand
    {
        /// <summary>The space left between legends placed in a row, metres.</summary>
        private const double Gap = 1.5;

        public static void Run(Document doc)
        {
            Editor ed = doc.Editor;
            TurnPathConventions conventions = TurnPathCommand.LoadConventions(ed, out _);
            string insunits = doc.Database.Insunits.ToString();
            bool every;
            using (var dialog = new LegendDialog(conventions, insunits, TurnPathCommand.UnitsWarningFor(doc)))
            {
                if (dialog.ShowDialog() != DialogResult.OK)
                {
                    return;
                }

                every = dialog.EveryVehicle;
            }

            try
            {
                // The side view is of a rigid vehicle: vehicles with trailers get no legend yet.
                List<DesignVehicle> vehicles = every
                    ? VehicleDialog.OfferedVehicles.Where(conventions.Vehicles.ContainsKey).Select(name => conventions.Vehicles[name]).Where(v => !v.IsArticulated).ToList()
                    : new List<DesignVehicle> { conventions.Vehicle(null) };
                if (vehicles.Count == 0 || vehicles[0].IsArticulated)
                {
                    ed.WriteMessage($"\nPointerPath: the {conventions.Vehicle(null).Name} tows a trailer, and legends are drawn for rigid vehicles only for now. Choose another vehicle.\n");
                    return;
                }

                PromptPointResult pick = ed.GetPoint(new PromptPointOptions(every
                    ? "\nLower left corner of the first legend: "
                    : $"\nLower left corner of the {vehicles[0].Name} legend: "));
                if (pick.Status != PromptStatus.OK)
                {
                    return;
                }

                DrawingUnits units = DrawingUnits.Resolve(SettingOf(conventions), insunits);
                Point2 at = units.ToModel(TurnPathCommand.Wcs(ed, pick.Value));
                var host = new CadDrawing(doc);
                foreach (DesignVehicle v in vehicles)
                {
                    at = new Point2(at.X + Place(ed, host, v, conventions, units, at) + Gap, at.Y);
                }
            }
            catch (ArgumentException ex)
            {
                ed.WriteMessage("\nPointerPath: " + ex.Message + "\n");
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nPointerPath: the legend failed: " + ex.Message + "\n");
            }
        }

        /// <summary>Places one vehicle's legend with its lower left corner at a point (metres). Gives back its width, metres.</summary>
        private static double Place(Editor ed, CadDrawing host, DesignVehicle v, TurnPathConventions conventions, DrawingUnits units, Point2 at)
        {
            TurnPathLayers layers = conventions.Layers.Resolve(v.Name);
            VehicleLegendDrawing legend = VehicleLegend.Draw(v, layers, conventions.TextHeight ?? 0.3, at);
            string name = CadDrawing.BlockNameFor(VehicleLegend.BlockName(v));
            Point2 corner = units.ToDrawing(at);

            // Layers that aren't in the drawing yet are made in the conventions' styles, as for a turning path.
            IEnumerable<string> wanted = legend.Entities.Select(e => e.Layer).Where(l => l != null).Select(l => l!).Concat(new[] { layers.Block });
            List<LayerSpec> missing = TurnPathDrafter.MissingLayers(wanted, host.GetDrawingInfo().Layers.Select(l => l.Name), conventions.LayerStyles);
            if (missing.Count > 0)
            {
                host.EnsureLayers(missing);
            }

            if (host.HasBlock(name))
            {
                // Already in this drawing: another copy of the same block.
                ItemResult inserted = host.CreateEntities(new EntitySpec[] { new BlockInsertSpec { BlockName = name, Position = corner, Layer = layers.Block } })[0];
                ed.WriteMessage(inserted.Ok
                    ? $"\nPointerPath: placed the {v.Name} legend: another copy of the block '{name}' already in this drawing. To have it drawn afresh (after changing the vehicle or the text height), rename or purge that block first.\n"
                    : $"\nPointerPath: the {v.Name} legend couldn't be placed: {inserted.Error}\n");
                return legend.Width;
            }

            IReadOnlyList<ItemResult> created = host.CreateEntities(legend.Entities.Select(units.ToDrawing).ToList());
            List<string> handles = created.Where(x => x.Ok && x.Handle != null).Select(x => x.Handle!).ToList();
            foreach (string error in created.Where(x => !x.Ok).Select(x => x.Error ?? "unknown error").Distinct())
            {
                ed.WriteMessage("\n  Not drawn: " + error);
            }

            if (handles.Count == 0)
            {
                throw new ArgumentException($"nothing of the {v.Name} legend could be drawn.");
            }

            BlockResult block = host.MakeBlock(handles, name, corner, layers.Block);
            ed.WriteMessage($"\nPointerPath: placed the {v.Name} legend as the block '{block.BlockName}' ({block.EntityCount} entities) on layer {layers.Block}" +
                            (units.IsMetres ? "" : $", in a drawing in {units.Name}") + ".\n");
            return legend.Width;
        }

        /// <summary>The conventions' drawing units setting, "auto" when it isn't one that is known.</summary>
        private static string SettingOf(TurnPathConventions conventions)
        {
            try
            {
                return DrawingUnits.Setting(conventions.DrawingUnits);
            }
            catch (ArgumentException)
            {
                return "auto";
            }
        }
    }
}
