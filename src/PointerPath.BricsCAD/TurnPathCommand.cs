using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using PointerPath.Core.Drawing;
using PointerPath.Core.Vehicles;
#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
#else
using Bricscad.ApplicationServices;
using Bricscad.EditorInput;
using Teigha.DatabaseServices;
using Teigha.Geometry;
#endif

namespace PointerPath.BricsCAD
{
    /// <summary>
    /// Draws a design vehicle's swept path: a dialog collects the options, the command prompts
    /// for the geometry (start point and direction, a curve to follow, destinations to drive to,
    /// or a start and a target to solve the movements between), and the result is drawn in one
    /// go, so it lands on the configured layers and is one UNDO step.
    ///
    /// PTDRIVE, PTQDRIVE and PTTEMPLATE are the simplified ways in: the Drive dialog, no dialog
    /// at all, and the Turning template dialog. PTPATH (and PTSOLVE and PTINOUT, which open it on
    /// their manoeuvre) is the earlier dialog with every option, until each manoeuvre has a
    /// dialog of its own.
    ///
    /// Everything that defines the path is kept as a <see cref="ManoeuvreRecord"/> and saved in
    /// the drawing with the entities, so PTEDIT can change the settings or the geometry and
    /// regenerate it.
    /// </summary>
    internal static class TurnPathCommand
    {
        /// <param name="startIn">The manoeuvre the dialog opens on (PTSOLVE opens it on Solve, PTINOUT on Solve in and out).</param>
        public static void Run(Document doc, TurnPathChoice.ManoeuvreMode? startIn = null)
        {
            Editor ed = doc.Editor;
            TurnPathConventions conventions = LoadConventions(ed, out string savePath);
            TurnPathChoice choice;
            using (var dialog = new TurnPathDialog(conventions, savePath, doc.Database.Insunits.ToString(), UnitsWarningFor(doc), null, startIn))
            {
                if (dialog.ShowDialog() != DialogResult.OK)
                {
                    return;
                }

                choice = dialog.Choice;
            }

            Draw(doc, choice, conventions, "To keep these, type them in the dialog and use Save as defaults.");
        }

        /// <summary>
        /// PTDRIVE: the Drive dialog (vehicle, conflict check, wheels, units, draw settings), then
        /// the vehicle is driven click by click. The dialog keeps every choice as it is made.
        /// </summary>
        public static void Drive(Document doc)
        {
            TurnPathConventions conventions = LoadConventions(doc.Editor, out _);
            string insunits = doc.Database.Insunits.ToString();
            using (var dialog = new DriveDialog(conventions, insunits, UnitsWarningFor(doc)))
            {
                if (dialog.ShowDialog() != DialogResult.OK)
                {
                    return;
                }
            }

            Draw(doc, DriveChoice(conventions, insunits), conventions, null);
        }

        /// <summary>
        /// PTTEMPLATE: the Turning template dialog (vehicle, turn angles, direction, straight before
        /// and after, units, draw settings), then the start point and direction are picked. The
        /// dialog keeps every choice.
        /// </summary>
        public static void Template(Document doc)
        {
            TurnPathConventions conventions = LoadConventions(doc.Editor, out _);
            string insunits = doc.Database.Insunits.ToString();
            using (var dialog = new TemplateDialog(conventions, insunits, UnitsWarningFor(doc)))
            {
                if (dialog.ShowDialog() != DialogResult.OK)
                {
                    return;
                }
            }

            Draw(doc, TemplateChoice(conventions, insunits), conventions, null);
        }

        /// <summary>PTQDRIVE: drives straight away, with the vehicle and settings the Drive dialog was last left with.</summary>
        public static void QuickDrive(Document doc)
        {
            Editor ed = doc.Editor;
            TurnPathConventions conventions = LoadConventions(ed, out _);
            TurnPathChoice choice = DriveChoice(conventions, doc.Database.Insunits.ToString());
            ed.WriteMessage($"\nPointerPath: quick drive with the {choice.Vehicle.Name} (turn radius {choice.Radius:0.##} m)" +
                            $"{(choice.TurnWheelsWhenStationary ? ", turning the wheels while stopped" : "")}" +
                            $"{(choice.ReverseEntry && choice.Vehicle.IsArticulated ? ", reversing in as AS 2890.2 does" : "")}, " +
                            $"{(choice.CheckConflicts ? "detecting conflicts" : "not detecting conflicts")}, in a drawing in {choice.Units.Name}. PTDRIVE changes these.");

            // Units that look wrong for the drawing are asked about once for each file; after that, said here.
            UnitsWarning unitsWarning = UnitsWarningFor(doc);
            if (unitsWarning.AlreadyAnswered && unitsWarning.Doubt(choice.Units) is string doubt)
            {
                ed.WriteMessage("\n  Warning: " + doubt + " PTDRIVE changes the units.");
            }
            else if (!unitsWarning.CarryOn(null, choice.Units, "(PTDRIVE changes the units.)"))
            {
                return;
            }

            Draw(doc, choice, conventions, null);
        }

        /// <summary>
        /// A drive as the conventions have it: the default vehicle (the last one chosen) at its
        /// minimum turn radius and with its own clearances, and the drive settings, what to draw
        /// and the layers as they stand. Conflicts, when they are checked, are checked against the
        /// layers in Conflict settings.
        /// </summary>
        private static TurnPathChoice DriveChoice(TurnPathConventions c, string? insunits)
        {
            TurnPathChoice choice = ChoiceFrom(c, insunits);
            choice.Mode = TurnPathChoice.ManoeuvreMode.Drive;
            choice.Reference = ReferencePoint.FrontAxle;
            choice.CheckConflicts = c.CheckConflicts;

            // The layers in Conflict settings (the default list until they are changed), so nothing is picked in the drawing.
            choice.ConflictLayers = c.ConflictLayers;
            choice.ObstructionLayers = c.ConflictLayers;
            return choice;
        }

        /// <summary>
        /// A turning template as the conventions have it: the default vehicle (the last one chosen)
        /// at its minimum turn radius, measured at the outer front wheel, through the template
        /// angles, left or right, with the straight travel before and after. The template dialog
        /// has no conflict check, so there is none.
        /// </summary>
        private static TurnPathChoice TemplateChoice(TurnPathConventions c, string? insunits)
        {
            TurnPathChoice choice = ChoiceFrom(c, insunits);
            choice.Mode = TurnPathChoice.ManoeuvreMode.Template;
            choice.Reference = ReferencePoint.OuterFrontWheel;
            choice.TurnAngles = c.TemplateAngles.Count > 0 ? c.TemplateAngles.ToList() : new List<double> { 90 };
            choice.Left = c.TemplateLeft;
            choice.CheckConflicts = false;
            return choice;
        }

        /// <summary>What the simplified dialogs' manoeuvres share: the vehicle, its radius and clearances, the units, what to draw.</summary>
        private static TurnPathChoice ChoiceFrom(TurnPathConventions c, string? insunits)
        {
            DesignVehicle v = c.Vehicle(null);
            string setting;
            try
            {
                setting = DrawingUnits.Setting(c.DrawingUnits);
            }
            catch (ArgumentException)
            {
                setting = "auto";
            }

            return new TurnPathChoice
            {
                Vehicle = v,
                Radius = v.MinTurnRadius,
                LeadIn = c.LeadIn,
                LeadOut = c.LeadOut,
                Turns = c.DriveTurnsMode,
                ArrivalHeading = c.DriveArrivalHeading,
                TurnWheelsWhenStationary = c.DriveTurnWheelsWhenStationary,
                ReverseEntry = c.DriveReverseEntry,
                ConflictLayers = c.ObstructionLayers.ToList(),
                SolveLayers = c.SolveLayers.ToList(),
                ObstructionLayers = c.ObstructionLayers.ToList(),
                ClearanceInside = v.ClearanceInside,
                ClearanceOutside = v.ClearanceOutside,
                Style = TurnPathStyle.From(c),
                Conventions = c,
                Units = DrawingUnits.Resolve(setting, insunits),
                UnitsSetting = setting,
            };
        }

        /// <summary>
        /// Prompts for the geometry of what was chosen, then solves (a solve), checks and draws it.
        /// </summary>
        /// <param name="keepLayersHint">What to say about keeping obstruction layers picked in the drawing, if anything.</param>
        private static void Draw(Document doc, TurnPathChoice choice, TurnPathConventions conventions, string? keepLayersHint)
        {
            Editor ed = doc.Editor;
            try
            {
                var record = new ManoeuvreRecord { Id = ManoeuvreStore.NewId(), Mode = ModeName(choice.Mode) };
                Apply(choice, record);
                if (!PromptGeometry(ed, record, choice, continueDrive: false))
                {
                    return;
                }

                if (!PromptObstructions(doc, record, keepLayersHint) || !Solve(doc, record, conventions, again: false))
                {
                    return;
                }

                Execute(doc, record, conventions, null, null);
            }
            catch (ArgumentException ex)
            {
                ed.WriteMessage("\nPointerPath: " + ex.Message + "\n");
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nPointerPath: the turning path failed: " + ex.Message + "\n");
            }
        }

        /// <summary>PTEDIT: pick a turning path, change its settings or geometry, and regenerate it.</summary>
        public static void Edit(Document doc)
        {
            Editor ed = doc.Editor;
            PromptEntityResult pick = ed.GetEntity(new PromptEntityOptions("\nSelect a turning path to edit (any part of it, or its block): "));
            if (pick.Status != PromptStatus.OK)
            {
                return;
            }

            try
            {
                ManoeuvreRecord? record = ManoeuvreStore.Find(doc, pick.ObjectId, out ManoeuvreStore.PickedBlock? block, out string? problem);
                if (record == null)
                {
                    ed.WriteMessage("\nPointerPath: " + problem + "\n");
                    return;
                }

                // What to erase once the new version is ready: the path exactly as it was saved.
                ManoeuvreRecord old = ManoeuvreRecord.FromJson(record.ToJson());

                // A block that was moved or rotated takes its manoeuvre with it.
                if (block != null && record.BlockBase != null && record.BlockBase.Length >= 2 && record.Mode != "follow")
                {
                    // The record is in metres; the block is where it is in the drawing.
                    Point2 now = DrawingUnits.Of(record.UnitsPerMetre).ToModel(new Point2(block.X, block.Y));
                    double dx = now.X - record.BlockBase[0], dy = now.Y - record.BlockBase[1];
                    if (Math.Abs(dx) + Math.Abs(dy) > 1e-6 || Math.Abs(block.Rotation) > 1e-9)
                    {
                        record.Transform(new Point2(record.BlockBase[0], record.BlockBase[1]), block.Rotation, dx, dy);
                        ed.WriteMessage(record.Mode == "solve"
                            ? "\nThe block has been moved since it was drawn; the manoeuvre is solved again where it is now."
                            : "\nThe block has been moved since it was drawn; the path is regenerated where it is now.");
                    }
                }

                TurnPathConventions conventions = LoadConventions(ed, out string savePath);
                if (!conventions.Vehicles.ContainsKey(record.Vehicle))
                {
                    ed.WriteMessage($"\nPointerPath: the {record.Vehicle} vehicle this path was drawn with isn't in turn-paths.json any more; choose another in the dialog.");
                }

                TurnPathChoice choice;
                using (var dialog = new TurnPathDialog(conventions, savePath, doc.Database.Insunits.ToString(), UnitsWarningFor(doc), record))
                {
                    if (dialog.ShowDialog() != DialogResult.OK)
                    {
                        return;
                    }

                    choice = dialog.Choice;
                }

                Apply(choice, record);

                var options = new PromptKeywordOptions(record.Mode == "solve"
                    ? "\nKeep the positions and regenerate, pick them again, or solve again (if the surroundings have changed)"
                    : "\nKeep the geometry and regenerate, pick it again, or (drive) continue from the end");
                options.Keywords.Add("Regenerate");
                options.Keywords.Add("Pick");
                if (record.Mode == "drive")
                {
                    options.Keywords.Add("Continue");
                }
                else if (record.Mode == "solve")
                {
                    options.Keywords.Add("Solve");
                }

                options.Keywords.Default = "Regenerate";
                options.AllowNone = true;
                PromptResult what = ed.GetKeywords(options);
                if (what.Status != PromptStatus.OK && what.Status != PromptStatus.None)
                {
                    return;
                }

                string action = what.Status == PromptStatus.OK ? what.StringResult : "Regenerate";
                if (action == "Pick")
                {
                    if (!PromptGeometry(ed, record, choice, continueDrive: false))
                    {
                        return;
                    }
                }
                else if (action == "Continue")
                {
                    if (!PromptGeometry(ed, record, choice, continueDrive: true))
                    {
                        return;
                    }
                }
                else if (record.Mode == "drive" && !choice.ArrivalHeading && !(choice.ReverseEntry && choice.Vehicle.IsArticulated))
                {
                    // Arrival directions switched off in the dialog (and not reversing in, which needs
                    // them): the destinations become free again.
                    foreach (DriveStop stop in record.Stops)
                    {
                        stop.HeadingDeg = null;
                    }
                }

                if (!PromptObstructions(doc, record, "To keep these, type them in the dialog and use Save as defaults.") || !Solve(doc, record, conventions, again: action == "Solve"))
                {
                    ed.WriteMessage("\n  The turning path was left as it was.\n");
                    return;
                }

                Execute(doc, record, conventions, old, block);
            }
            catch (ArgumentException ex)
            {
                ed.WriteMessage("\nPointerPath: " + ex.Message + " The turning path was left as it was.\n");
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nPointerPath: editing the turning path failed: " + ex.Message + "\n");
            }
        }

        internal static TurnPathConventions LoadConventions(Editor ed, out string savePath)
        {
            PointerPathSettings settings = PointerPathSettings.Load();
            TurnPathConventions? conventions = settings.LoadTurnPathConventions(out string? loadError, out List<string> notes);
            if (conventions == null)
            {
                ed.WriteMessage($"\nPointerPath: the turning path conventions couldn't be loaded ({loadError}); using the built-in B99/B85 defaults.\n");
                conventions = TurnPathConventions.Default();
                settings.LastUsed?.ApplyTo(conventions);
            }

            foreach (string note in notes)
            {
                ed.WriteMessage($"\nPointerPath: {note}\n");
            }

            savePath = string.IsNullOrWhiteSpace(settings.TurnPathsFile)
                ? PointerPathSettings.UserTurnPathsPath
                : Environment.ExpandEnvironmentVariables(settings.TurnPathsFile!);
            return conventions;
        }

        private static string ModeName(TurnPathChoice.ManoeuvreMode mode) =>
            mode == TurnPathChoice.ManoeuvreMode.Template ? "template" : mode == TurnPathChoice.ManoeuvreMode.Follow ? "follow"
            : mode == TurnPathChoice.ManoeuvreMode.Solve || mode == TurnPathChoice.ManoeuvreMode.SolveInOut ? "solve" : "drive";

        /// <summary>Copies the dialog's settings onto a record, leaving its manoeuvre and geometry alone.</summary>
        private static void Apply(TurnPathChoice c, ManoeuvreRecord r)
        {
            r.Vehicle = c.Vehicle.Name;
            if (r.Mode != "follow")
            {
                r.Radius = c.Radius;
            }

            // A path told its drawing is in other units than it was drawn with stays where it is in the drawing.
            r.SetUnits(c.Units.PerMetre);

            r.TurnAngles = c.TurnAngles.ToList();
            r.Left = c.Left;
            r.LeadIn = c.LeadIn;
            r.LeadOut = c.LeadOut;
            r.Reference = c.Reference == ReferencePoint.RearAxle ? "rear_axle" : c.Reference == ReferencePoint.FrontAxle ? "front_axle" : "outer_front_wheel";
            r.Reverse = c.Reverse;
            r.Turns = c.Turns == TurnPathBuilder.DriveTurns.Corner ? "corner" : "arc";
            r.TurnWheelsWhenStationary = c.TurnWheelsWhenStationary;
            r.ReverseEntry = c.ReverseEntry;
            r.ClearanceInside = c.ClearanceInside;
            r.ClearanceOutside = c.ClearanceOutside;
            r.Layers = c.Style.Layers.Clone();
            r.Draw = c.Style.Draw.Clone();
            r.OutlineInterval = c.Style.OutlineInterval;
            r.TextHeight = c.Style.TextHeight;
            r.CheckConflicts = c.CheckConflicts;
            r.ObstructionLayers = c.ObstructionLayers.ToList();
            if (r.Mode == "solve")
            {
                // One clearance, the same on both sides, and always checked against the layers it was solved between.
                r.ClearanceOutside = r.ClearanceInside;
                r.CheckConflicts = true;
            }
        }

        // ---------------------------------------------------------------- geometry

        /// <summary>Prompts for the geometry the record's manoeuvre needs. False when the user cancels.</summary>
        private static bool PromptGeometry(Editor ed, ManoeuvreRecord r, TurnPathChoice c, bool continueDrive)
        {
            DesignVehicle v = c.Vehicle;
            DrawingUnits units = DrawingUnits.Of(r.UnitsPerMetre);
            var preview = new PreviewBuilder();
            switch (r.Mode)
            {
                case "template":
                {
                    if (!PickStartAndHeading(ed, units, "\nStart point (centre of the rear axle of the parked vehicle): ", out Point2 s, out double heading,
                        (at, cursor) => preview.Specs(TurnPathBuilder.Template(new TurnTemplate
                        {
                            Vehicle = v,
                            Start = at,
                            Heading = Math.Atan2(cursor.Y - at.Y, cursor.X - at.X),
                            Radius = r.Radius,
                            TurnAngleDeg = r.TurnAngles.Max(),
                            Left = r.Left,
                            LeadIn = r.LeadIn,
                            LeadOut = r.LeadOut,
                            Reference = r.ReferencePointKind,
                        }))))
                    {
                        return false;
                    }

                    r.Start = new[] { s.X, s.Y };
                    r.HeadingDeg = heading * 180 / Math.PI;
                    return true;
                }

                case "follow":
                {
                    var options = new PromptEntityOptions("\nSelect the line, arc or polyline the vehicle follows (pick near the end it starts from): ");
                    options.SetRejectMessage("\nThat isn't a line, arc, circle or polyline.");
                    options.AddAllowedClass(typeof(Curve), false);
                    PromptEntityResult res = ed.GetEntity(options);
                    if (res.Status != PromptStatus.OK)
                    {
                        return false;
                    }

                    Point2 near = units.ToModel(Wcs(ed, res.PickedPoint));
                    r.FollowHandle = res.ObjectId.Handle.ToString();
                    r.FollowNear = new[] { near.X, near.Y };
                    return true;
                }

                case "drive":
                    return Drive(ed, r, c, preview, continueDrive);

                case "solve":
                {
                    List<EntitySpec>? Parked(Point2 at, Point2 cursor) => PreviewBuilder.Vehicle(v, new VehiclePose(at, Math.Atan2(cursor.Y - at.Y, cursor.X - at.X)));
                    if (c.Mode == TurnPathChoice.ManoeuvreMode.SolveInOut)
                    {
                        return PickInAndOut(ed, r, v, units, Parked);
                    }

                    r.Via = null;
                    r.Boundary = null;
                    if (!PickStartAndHeading(ed, units, "\nStart position (centre of the rear axle of the vehicle): ", out Point2 from, out double facing, Parked))
                    {
                        return false;
                    }

                    // The vehicle at the start stays on screen while the target is placed.
                    List<EntitySpec> atStart = PreviewBuilder.Vehicle(v, new VehiclePose(from, facing));
                    if (!PickStartAndHeading(ed, units, "\nTarget position (centre of the rear axle where the vehicle ends up): ", out Point2 to, out double arriving, Parked,
                        "\nDirection the vehicle faces at the target (pick a point ahead of it): ", atStart))
                    {
                        return false;
                    }

                    r.Start = new[] { from.X, from.Y };
                    r.HeadingDeg = facing * 180 / Math.PI;
                    r.Target = new[] { to.X, to.Y };
                    r.TargetHeadingDeg = arriving * 180 / Math.PI;
                    return true;
                }

                default:
                    return false;
            }
        }

        /// <summary>
        /// The 3-point solve: where the vehicle arrives, where it stops on the site, and where it
        /// leaves, each with the way it faces; then, optionally, the site boundary across the
        /// driveway, which it may only cross driving forwards.
        /// </summary>
        private static bool PickInAndOut(Editor ed, ManoeuvreRecord r, DesignVehicle v, DrawingUnits units, Func<Point2, Point2, List<EntitySpec>?> parked)
        {
            if (!PickStartAndHeading(ed, units, "\nEntry: where the vehicle arrives (centre of its rear axle, before it turns in): ", out Point2 entry, out double arriving, parked))
            {
                return false;
            }

            // Each vehicle placed stays on screen while the next is.
            List<EntitySpec> shown = PreviewBuilder.Vehicle(v, new VehiclePose(entry, arriving));
            if (!PickStartAndHeading(ed, units, "\nStop on the site: where the vehicle stands (centre of its rear axle): ", out Point2 stop, out double standing, parked,
                "\nDirection the vehicle faces at the stop (pick a point ahead of it): ", shown))
            {
                return false;
            }

            shown.AddRange(PreviewBuilder.Vehicle(v, new VehiclePose(stop, standing)));
            if (!PickStartAndHeading(ed, units, "\nExit: where the vehicle leaves to (centre of its rear axle, once it has turned out): ", out Point2 exit, out double leaving, parked,
                "\nDirection of travel at the exit (pick a point ahead of the vehicle): ", shown))
            {
                return false;
            }

            r.Start = new[] { entry.X, entry.Y };
            r.HeadingDeg = arriving * 180 / Math.PI;
            r.Via = new[] { stop.X, stop.Y };
            r.ViaHeadingDeg = standing * 180 / Math.PI;
            r.Target = new[] { exit.X, exit.Y };
            r.TargetHeadingDeg = leaving * 180 / Math.PI;
            r.Boundary = null;

            // The boundary line is optional: Enter leaves it out.
            shown.AddRange(PreviewBuilder.Vehicle(v, new VehiclePose(exit, leaving)));
            var first = new PromptPointOptions("\nSite boundary across the driveway, which the vehicle may only cross forwards: first point (Enter for none): ") { AllowNone = true };
            PromptPointResult a = ed.GetPoint(first);
            if (a.Status != PromptStatus.OK)
            {
                return a.Status == PromptStatus.None;
            }

            Point2 start = units.ToModel(Wcs(ed, a.Value));
            var jig = new TurnPathJig(units, "\nSecond point of the boundary line: ", a.Value.TransformBy(ed.CurrentUserCoordinateSystem), null,
                cursor => new List<EntitySpec> { new LineSpec { Start = start, End = cursor } }, shown);
            PromptResult b = ed.Drag(jig);
            if (b.Status != PromptStatus.OK)
            {
                return false;
            }

            Point2 end = jig.Point2;
            if (Distance(start, end) < 1e-6)
            {
                throw new ArgumentException("The two points of the boundary line must be apart.");
            }

            r.Boundary = new[] { start.X, start.Y, end.X, end.Y };
            return true;
        }

        /// <summary>
        /// Drive mode: each click is where the vehicle goes next (or, for a click inside its turning
        /// circle, the nearest place it can get to), forwards when the destination is
        /// ahead and in reverse when it is behind (with trailers: behind the last trailer, which is
        /// then what goes to the destination). With the arrival direction on, a second pick
        /// says which way the vehicle faces there (turn, straight, turn). Every leg keeps its own
        /// swept path, so a three-point turn is three legs. U takes the last leg back, D switches
        /// the arrival direction on or off, Enter finishes.
        /// </summary>
        private static bool Drive(Editor ed, ManoeuvreRecord r, TurnPathChoice c, PreviewBuilder preview, bool continueDrive)
        {
            DesignVehicle v = c.Vehicle;
            DrawingUnits units = DrawingUnits.Of(r.UnitsPerMetre);
            TurnPathConventions conv = c.Conventions;
            // Each leg: where it went, where it left the vehicle (and any trailers), its graphics, and
            // which way it left the front wheels pointing, so the next leg carries on from there.
            var legs = new List<(DriveStop Stop, VehiclePose End, List<EntitySpec> Graphics, IReadOnlyList<double>? Trailers, double Wheels)>();
            if (continueDrive)
            {
                // The existing legs, as drawn: the new ones carry on from where they end.
                ManoeuvrePlan plan = ManoeuvrePlanner.Plan(r, conv);
                for (int i = 0; i < plan.Legs.Count; i++)
                {
                    TurnPathResult result = plan.Legs[i].Result;
                    legs.Add((r.Stops[i], result.Poses[result.Poses.Count - 1], preview.Specs(result, startVehicle: false), result.Trailers.Count > 0 ? result.EndTrailerHeadings : null, result.EndWheelHeading));
                }
            }
            else
            {
                // The start is picked by the front axle, as every destination ahead is: the point that
                // leads the vehicle. The record keeps the rear axle, a wheelbase behind it.
                VehiclePose FrontAt(Point2 front, double facing) =>
                    new VehiclePose(new Point2(front.X - v.Wheelbase * Math.Cos(facing), front.Y - v.Wheelbase * Math.Sin(facing)), facing);
                if (!PickStartAndHeading(ed, units, "\nStart point (centre of the front axle of the vehicle): ", out Point2 start, out double heading,
                    (at, cursor) => PreviewBuilder.Vehicle(v, FrontAt(at, Math.Atan2(cursor.Y - at.Y, cursor.X - at.X)))))
                {
                    return false;
                }

                Point2 rearAxle = FrontAt(start, heading).RearAxle;
                r.Start = new[] { rearAxle.X, rearAxle.Y };
                r.HeadingDeg = heading * 180 / Math.PI;
            }

            var startPose = new VehiclePose(r.StartPoint, r.HeadingDeg * Math.PI / 180);
            int kept = legs.Count; // legs that were already there can't be undone past
            // Reversing in as the standard does is to a destination and a direction: ask for both.
            bool askHeading = c.ArrivalHeading || (r.ReverseEntry && v.IsArticulated);
            while (true)
            {
                VehiclePose from = legs.Count > 0 ? legs[legs.Count - 1].End : startPose;
                IReadOnlyList<double>? towed = legs.Count > 0 ? legs[legs.Count - 1].Trailers : null;
                double? wheels = legs.Count > 0 ? legs[legs.Count - 1].Wheels : (double?)null;
                List<EntitySpec> fixedGraphics = PreviewBuilder.Vehicle(v, startPose);
                fixedGraphics.AddRange(legs.SelectMany(l => l.Graphics));

                bool canUndo = legs.Count > kept;
                string prompt = legs.Count == 0
                    ? (v.IsArticulated
                        ? "\nWhere the vehicle drives to (ahead = forward, behind the trailer = reverse the trailer to there) or [Direction]: "
                        : "\nWhere the vehicle drives to (ahead = forward, behind = reverse) or [Direction]: ")
                    : canUndo ? "\nNext destination or [Undo/Direction] (Enter to finish): " : "\nNext destination or [Direction] (Enter to finish): ";
                Point2 fromInDrawing = units.ToDrawing(from.ToWorld(v.Wheelbase, 0));   // the rubber band runs from the front axle
                var jig = new TurnPathJig(units, prompt, new Point3d(fromInDrawing.X, fromInDrawing.Y, 0), canUndo ? new[] { "Undo", "Direction" } : new[] { "Direction" },
                    cursor =>
                    {
                        // A cursor inside the turning circle shows the nearest place the vehicle can get to.
                        TurnPathBuilder.DriveLeg? leg = TurnPathBuilder.DriveToNearest(v, from, cursor, out _, r.Radius, null, r.TurnsKind, towed, wheels, r.TurnWheelsWhenStationary);
                        if (leg == null)
                        {
                            return null;
                        }

                        return preview.Specs(leg.Request, startVehicle: false);
                    },
                    fixedGraphics);
                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.None)
                {
                    break;
                }

                if (res.Status == PromptStatus.Keyword)
                {
                    if (string.Equals(res.StringResult, "Direction", StringComparison.OrdinalIgnoreCase))
                    {
                        askHeading = !askHeading;
                        ed.WriteMessage(askHeading
                            ? "\n  Arrival direction on: after each destination, pick which way the vehicle faces there."
                            : "\n  Arrival direction off: the vehicle arrives however the turn leaves it.");
                    }
                    else if (canUndo)
                    {
                        legs.RemoveAt(legs.Count - 1);
                    }

                    continue;
                }

                if (res.Status != PromptStatus.OK)
                {
                    return false;
                }

                // A click inside the turning circle is a click on the nearest place the vehicle can get to, as previewed.
                Point2 clicked = jig.Point2, target = clicked;
                bool movedOut = TurnPathBuilder.DriveToNearest(v, from, clicked, out Point2 reached, r.Radius, null, r.TurnsKind, towed, wheels, r.TurnWheelsWhenStationary) != null
                                && Distance(reached, clicked) > 1e-9;
                if (movedOut)
                {
                    target = reached;
                }

                var stop = new DriveStop { Point = new[] { target.X, target.Y } };
                if (askHeading)
                {
                    var facing = new TurnPathJig(units, "\nDirection the vehicle faces on arrival (pick a point, or Enter to leave it free): ", jig.Point, null,
                        cursor =>
                        {
                            if (Distance(target, cursor) < 1e-6)
                            {
                                return null;
                            }

                            TurnPathBuilder.DriveLeg? leg = TurnPathBuilder.DriveToPose(v, from, target, Math.Atan2(cursor.Y - target.Y, cursor.X - target.X), r.Radius, null, towed, r.ReverseEntry);
                            if (leg == null)
                            {
                                return null;
                            }

                            return preview.Specs(leg.Request, startVehicle: false);
                        },
                        fixedGraphics);
                    PromptResult dir = ed.Drag(facing);
                    if (dir.Status == PromptStatus.OK && Distance(target, facing.Point2) > 1e-6)
                    {
                        stop.HeadingDeg = Math.Atan2(facing.Point2.Y - target.Y, facing.Point2.X - target.X) * 180 / Math.PI;
                    }
                    else if (dir.Status != PromptStatus.None)
                    {
                        continue; // Esc: choose the destination again
                    }
                }

                TurnPathBuilder.DriveLeg? chosen = ManoeuvrePlanner.Leg(v, from, stop, r.Radius, r.TurnsKind, towed, wheels, r.TurnWheelsWhenStationary, r.ReverseEntry);
                if (chosen == null)
                {
                    ed.WriteMessage(stop.HeadingDeg != null
                        ? "\nThe vehicle can't arrive there facing that way in one leg (it would need a loop, or the turns overlap). Pick another direction, or get closer in an earlier leg."
                        : v.IsArticulated
                            ? "\nThe vehicle can't get there in one leg: the point is too close, inside its turning circle, or more than a half turn away. Reversing, the last trailer goes to the point and has to line up on it from where the trailers are now: click further away, or drive forward to straighten up first."
                            : "\nThe vehicle can't get there in one leg: the point is too close, or more than a half turn away. Click further away, or drive past and reverse.");
                    continue;
                }

                // Simulate now so the next leg starts from the real end pose, and keep its graphics on screen.
                TurnPathRequest req = chosen.Request;
                req.Step = conv.Step;
                req.Tolerance = conv.Tolerance;
                req.ClearanceInside = r.ClearanceInside;
                req.ClearanceOutside = r.ClearanceOutside;
                TurnPathResult result = TurnPathSimulator.Simulate(req);
                ed.WriteMessage($"\n  Leg {legs.Count + 1}: {ManoeuvrePlanner.Describe(chosen)}.");
                if (movedOut && stop.HeadingDeg == null)
                {
                    ed.WriteMessage($"\n    The point clicked is tighter than the {v.Name} can turn: it went to the nearest it can reach, {Distance(target, clicked):0.00} m away.");
                }

                foreach (string warning in result.Warnings)
                {
                    ed.WriteMessage($"\n    {warning}");
                }

                legs.Add((stop, result.Poses[result.Poses.Count - 1], preview.Specs(result, startVehicle: false), result.Trailers.Count > 0 ? result.EndTrailerHeadings : null, result.EndWheelHeading));
            }

            if (legs.Count == 0)
            {
                ed.WriteMessage("\nPointerPath: no destinations were clicked, so nothing was drawn.\n");
                return false;
            }

            r.Stops = legs.Select(l => l.Stop).ToList();
            return true;
        }

        /// <summary>Start point, then the direction of travel from a second point, with a live preview.</summary>
        private static bool PickStartAndHeading(Editor ed, DrawingUnits units, string startPrompt, out Point2 start, out double heading, Func<Point2, Point2, List<EntitySpec>?> previewAt,
            string? headingPrompt = null, List<EntitySpec>? fixedGraphics = null)
        {
            start = default;
            heading = 0;
            PromptPointResult first = ed.GetPoint(new PromptPointOptions(startPrompt));
            if (first.Status != PromptStatus.OK)
            {
                return false;
            }

            Point2 s = units.ToModel(Wcs(ed, first.Value));
            Point3d startWcs = first.Value.TransformBy(ed.CurrentUserCoordinateSystem);
            var jig = new TurnPathJig(units, headingPrompt ?? "\nDirection of travel (pick a point ahead of the vehicle): ", startWcs, null,
                cursor => Distance(s, cursor) < 1e-6 ? null : previewAt(s, cursor), fixedGraphics);
            PromptResult ahead = ed.Drag(jig);
            if (ahead.Status != PromptStatus.OK)
            {
                return false;
            }

            Point2 a = jig.Point2;
            if (Distance(s, a) < 1e-6)
            {
                throw new ArgumentException("The direction point must be away from the start point.");
            }

            start = s;
            heading = Math.Atan2(a.Y - s.Y, a.X - s.X);
            return true;
        }

        /// <summary>
        /// With the conflict check on and no layers given, asks for objects on the obstruction layers.
        /// False only when a solve is left with nothing to manoeuvre between.
        /// </summary>
        private static bool PromptObstructions(Document doc, ManoeuvreRecord r, string? keepLayersHint)
        {
            bool solve = r.Mode == "solve";
            if ((!r.CheckConflicts && !solve) || r.ObstructionLayers.Count > 0)
            {
                return true;
            }

            Editor ed = doc.Editor;
            var options = new PromptSelectionOptions
            {
                MessageForAdding = solve
                    ? "\nSelect objects on the layers that bound the space (kerbs, walls, columns): "
                    : "\nSelect objects on the obstruction layers (kerbs, walls, columns), or Enter to skip the conflict check: ",
            };
            PromptSelectionResult res = ed.GetSelection(options);
            if (res.Status != PromptStatus.OK)
            {
                ed.WriteMessage(solve
                    ? "\nPointerPath: a manoeuvre is solved between the linework on the obstruction layers; none were given, so nothing was done.\n"
                    : "\nNo obstruction layers, so conflicts aren't checked.");
                return !solve;
            }

            r.ObstructionLayers = ObstructionScanner.LayersOf(doc, res.Value.GetObjectIds());
            ed.WriteMessage($"\n{(solve ? "Manoeuvring between" : "Checking against")}: {string.Join(", ", r.ObstructionLayers)}.{(keepLayersHint != null ? " " + keepLayersHint : "")}");
            return true;
        }

        /// <summary>
        /// Solve mode: finds the forward and reverse movements from the start to the target between
        /// the linework on the obstruction layers, and keeps them with the record. Skipped when the
        /// record is already solved for its settings (unless asked to solve <paramref name="again"/>).
        /// False, with the reason printed, when there is no solution.
        /// </summary>
        private static bool Solve(Document doc, ManoeuvreRecord r, TurnPathConventions conv, bool again)
        {
            if (r.Mode != "solve" || (!again && !r.NeedsSolving))
            {
                return true;
            }

            Editor ed = doc.Editor;
            var host = new CadDrawing(doc);
            ed.WriteMessage($"\nPointerPath: solving the manoeuvre (up to {conv.SolverTimeLimit:0} s)...");
            List<string> own = ManoeuvrePlanner.OwnLayers(r, conv);
            DrawingUnits units = DrawingUnits.Of(r.UnitsPerMetre);
            SolveResult result = ManoeuvrePlanner.Solve(r, conv, (min, max) => units.ToModel(host.Obstructions(r.ObstructionLayers, units.ToDrawing(min), units.ToDrawing(max), own)));
            ed.WriteMessage($"\n  {result.ObstructionsUsed} object(s) on the obstruction layers in range; {result.Expansions:N0} positions tried in {result.Seconds:0.0} s.");
            if (result.ObstructionsUsed == 0)
            {
                ed.WriteMessage("\n  Nothing on those layers is near the start or the target, so the vehicle was free to go anywhere. Check the layer names.");
            }

            if (!result.Solved)
            {
                ed.WriteMessage($"\n  {result.Summary()}" +
                                "\n  Check the start and target positions and which way the vehicle faces at each. For a larger area or a longer search, " +
                                "raise solver_search_margin or solver_time_limit in turn-paths.json.\n");
                return false;
            }

            if (result.In == null && result.Movements > 3 && r.SolveClearance > 0.05)
            {
                ed.WriteMessage("\n  That is a lot of shuffling: with a smaller clearance it may take fewer movements.");
            }

            if (result.In != null)
            {
                ed.WriteMessage(r.Boundary != null
                    ? "\n  It only crosses the boundary line you picked driving forwards."
                    : "\n  No boundary line was picked: its first movement in and last movement out are forwards, but check where it crosses the boundary.");
            }

            return true;
        }

        // ------------------------------------------------------------------ drawing

        /// <summary>
        /// Plans, checks and draws a record, saves it with its entities, and reports. When
        /// <paramref name="old"/> is given its entities are erased first, but only once the new
        /// version has been planned successfully.
        /// </summary>
        private static void Execute(Document doc, ManoeuvreRecord r, TurnPathConventions conv, ManoeuvreRecord? old, ManoeuvreStore.PickedBlock? pickedBlock)
        {
            Editor ed = doc.Editor;
            var host = new CadDrawing(doc);

            // The plan is in metres: what it reads from the drawing is converted on the way in, and
            // what it draws on the way out.
            DrawingUnits units = DrawingUnits.Of(r.UnitsPerMetre);
            ManoeuvrePlan plan = ManoeuvrePlanner.Plan(r, conv, handle =>
            {
                EntitySpec? curve = host.GetCurves(new[] { handle }).Values.FirstOrDefault();
                return curve == null ? null : units.ToModel(curve);
            });
            DesignVehicle v = plan.Vehicle;
            var warnings = new List<string>(plan.Warnings);
            TurnPathLayers layers = r.Layers.Resolve(v.Name);

            ConflictReport? conflicts = null;
            if (r.CheckConflicts && r.ObstructionLayers.Count > 0)
            {
                var (min, max) = ConflictChecker.Window(plan.Results);
                conflicts = ConflictChecker.Check(plan.Results, units.ToModel(host.Obstructions(r.ObstructionLayers, units.ToDrawing(min), units.ToDrawing(max), ManoeuvrePlanner.OwnLayers(r, conv))));
            }

            List<DraftedEntity> drafted = ManoeuvrePlanner.Draft(plan, r, conv);
            if (conflicts != null)
            {
                drafted.AddRange(ConflictChecker.Draw(conflicts, layers.Conflict, r.TextHeight));
            }

            if (drafted.Count == 0)
            {
                ed.WriteMessage("\nPointerPath: nothing to draw (every part is switched off).\n");
                return;
            }

            drafted = units.ToDrawing(drafted);

            if (old != null)
            {
                ManoeuvreStore.Erase(doc, old, pickedBlock);
            }

            DrawingInfo info = host.GetDrawingInfo();
            List<LayerSpec> missing = TurnPathDrafter.MissingLayers(
                drafted.Select(d => d.Spec.Layer).Where(l => l != null).Select(l => l!).Concat(r.Draw.Block ? new[] { layers.Block } : new string[0]),
                info.Layers.Select(l => l.Name),
                conv.LayerStyles);
            if (missing.Count > 0)
            {
                host.EnsureLayers(missing);
            }

            IReadOnlyList<ItemResult> created = host.CreateEntities(drafted.Select(d => d.Spec).ToList());
            List<string> handles = created.Where(x => x.Ok && x.Handle != null).Select(x => x.Handle!).ToList();
            List<string> failed = created.Where(x => !x.Ok).Select(x => x.Error ?? "unknown error").Distinct().ToList();
            r.Handles = handles;
            r.BlockName = null;
            r.BlockHandle = null;
            r.BlockBase = null;

            string blockNote = "";
            if (r.Draw.Block && handles.Count > 0)
            {
                try
                {
                    Point2 basePoint = plan.StartPoint;
                    BlockResult block = host.MakeBlock(handles, $"{v.Name} turning path", units.ToDrawing(basePoint), layers.Block);
                    r.BlockName = block.BlockName;
                    r.BlockHandle = block.Handle;
                    r.BlockBase = new[] { basePoint.X, basePoint.Y };
                    blockNote = $"\n  Made block '{block.BlockName}' ({block.EntityCount} entities) on layer {layers.Block}, inserted at the vehicle's start point.";
                }
                catch (System.Exception ex)
                {
                    blockNote = "\n  Couldn't make the block (the entities are left as drawn): " + ex.Message;
                }
            }

            try
            {
                ManoeuvreStore.Save(doc, r);
            }
            catch (System.Exception ex)
            {
                warnings.Add("The path was drawn, but its settings couldn't be saved for PTEDIT: " + ex.Message);
            }

            ed.WriteMessage($"\nPointerPath: {(old != null ? "regenerated" : "drew")} the {v.Name} turning path, {handles.Count} entities" +
                            (missing.Count > 0 ? $" (created layers: {string.Join(", ", missing.Select(m => m.Name))})" : "") +
                            (units.IsMetres ? "" : $", in a drawing in {units.Name}") + ".");
            if (r.Mode == "solve" && r.SolvedSummary != null)
            {
                ed.WriteMessage("\n  " + r.SolvedSummary);
            }

            int n = 0;
            foreach (PlannedLeg leg in plan.Legs)
            {
                n++;
                TurnPathResult result = leg.Result;
                string tightest = double.IsInfinity(result.TightestRadius) ? "straight" : $"tightest turn R {result.TightestRadius:0.00} m at the front axle, outside";
                string name = leg.Description != null ? $"Leg {n} ({leg.Description})" : leg.Label;
                string folds = result.Trailers.Count > 0 ? $", sharpest fold between units {result.MaxArticulationDeg:0} deg" : "";
                ed.WriteMessage($"\n  {name}: path {result.PathLength:0.0} m, net turn {result.NetTurnDeg:0} deg, {tightest} (minimum {v.MinTurnRadius:0.0} m)" +
                                $"{folds}, clearances {result.ClearanceLeft * 1000:0} mm left / {result.ClearanceRight * 1000:0} mm right");
            }

            if (conflicts != null)
            {
                ed.WriteMessage("\n  " + conflicts.Summary());
                if (conflicts.ObstructionsChecked == 0)
                {
                    ed.WriteMessage($"\n    Looked on: {string.Join(", ", r.ObstructionLayers)}. If the kerbs and walls are on other layers, name them in the dialog (Conflict settings in PTDRIVE).");
                }

                foreach (Conflict k in conflicts.Conflicts.OrderByDescending(k => k.Shortfall).Take(10))
                {
                    // Where it is in the drawing: to the centimetre in metres, to the unit otherwise.
                    Point2 at = units.ToDrawing(k.At);
                    string places = units.IsMetres ? "0.00" : "0";
                    ed.WriteMessage($"\n    {(plan.Legs.Count > 1 ? $"Leg {k.Leg}: " : "")}{k.Describe()} at {at.X.ToString(places)}, {at.Y.ToString(places)}");
                }

                if (conflicts.Conflicts.Count > 10)
                {
                    ed.WriteMessage($"\n    ...and {conflicts.Conflicts.Count - 10} more, all marked on layer {layers.Conflict}.");
                }
            }

            ed.WriteMessage(blockNote);
            foreach (string w in warnings.Distinct())
            {
                ed.WriteMessage("\n  Warning: " + w);
            }

            foreach (string f in failed)
            {
                ed.WriteMessage("\n  Not drawn: " + f);
            }

            ed.WriteMessage("\n  Change it later with PTEDIT.\n");
        }

        /// <summary>The units question for a drawing: asked once for each drawing file.</summary>
        internal static UnitsWarning UnitsWarningFor(Document doc) => new UnitsWarning(doc.Name, DrawingExtent(doc));

        /// <summary>
        /// How big the drawing is: the larger of the width and height of its extents, in drawing
        /// units. Null when it has none (an empty drawing). The dialogs use it to question the units.
        /// </summary>
        internal static double? DrawingExtent(Document doc)
        {
            try
            {
                Point3d min = doc.Database.Extmin, max = doc.Database.Extmax;
                if (min.X > max.X || min.Y > max.Y)
                {
                    return null;
                }

                return Math.Max(max.X - min.X, max.Y - min.Y);
            }
            catch (System.Exception)
            {
                return null;
            }
        }

        private static double Distance(Point2 a, Point2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        /// <summary>Prompt results are in the current UCS; the simulator works in world coordinates.</summary>
        internal static Point2 Wcs(Editor ed, Point3d ucs)
        {
            Point3d w = ucs.TransformBy(ed.CurrentUserCoordinateSystem);
            return new Point2(w.X, w.Y);
        }
    }
}
