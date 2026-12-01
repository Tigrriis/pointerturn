using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PointerPath.Core.Drawing;
using PointerPath.Core.Geometry;
using PointerPath.Core.Vehicles;
using Xunit;

namespace PointerPath.Core.Tests
{
    /// <summary>AS/NZS 2890.1 Appendix C ground clearance template checks.</summary>
    public class GroundClearanceTests
    {
        private static TurnPathConventions Conventions() =>
            TurnPathConventions.Load(Path.Combine(AppContext.BaseDirectory, "turn-paths.json"));

        private static GroundProfile Profile(params (double Ch, double Z)[] pts) => new GroundProfile(pts.Select(p => new GroundPoint(p.Ch, p.Z)));

        /// <summary>A crest: up at +g, then down at -g, 20 m each side.</summary>
        private static GroundProfile Crest(double grade) => Profile((0, 0), (20, 20 * grade), (40, 0));

        /// <summary>Flat, then a ramp climbing at the grade.</summary>
        private static GroundProfile Ramp(double grade) => Profile((0, 0), (20, 0), (40, 20 * grade));

        [Fact]
        public void TemplateMatchesFigureC1()
        {
            // Figure C1: 120 mm under the body, level until the line from a wheel's contact point at
            // 10 degrees rises above it (0.12 / tan 10 = 0.68 m beyond the axle), then that line.
            double t10 = Math.Tan(10 * Math.PI / 180), beyond = 0.12 / t10;
            DesignVehicle v = DesignVehicle.B99;
            (double X, double Z)[] t = v.UndersideTemplate();
            Assert.Equal(6, t.Length);
            Assert.Equal(-1.2, t[0].X, 9);                        // rear extremity: 1200 behind the rear axle
            Assert.Equal(1.2 * t10, t[0].Z, 9);                   // 0.21 m up: Figure C1 measures 0.21
            Assert.Equal((-beyond, 0.12), (t[1].X, Math.Round(t[1].Z, 9)));
            Assert.Equal((0.0, 0.12), t[2]);                      // 120 mm at the rear axle
            Assert.Equal((3.05, 0.12), t[3]);                     // and at the front axle
            Assert.Equal(3.05 + beyond, t[4].X, 9);
            Assert.Equal(4.0, t[5].X, 9);                         // front extremity: 950 ahead of the front axle
            Assert.Equal(0.95 * t10, t[5].Z, 9);

            // The B85: 920 front, 2800 wheelbase, 1190 rear.
            (double X, double Z)[] b85 = DesignVehicle.B85.UndersideTemplate();
            Assert.Equal(-1.19, b85[0].X, 9);
            Assert.Equal(2.8 + 0.92, b85[b85.Length - 1].X, 9);

            // A lower clearance is level for less: the line meets it sooner.
            (double X, double Z)[] low = DesignVehicle.B85.UndersideTemplate(0.08);
            Assert.Equal(-0.08 / t10, low[1].X, 9);
            Assert.Equal(0.08, low[1].Z, 9);
            Assert.Equal(1.19 * t10, low[0].Z, 9);                // the extremity doesn't move
        }

        [Fact]
        public void FlatGroundGivesTheFullClearance()
        {
            GroundClearanceResult r = GroundClearanceChecker.CheckProfile(Profile((0, 10), (30, 10)), DesignVehicle.B99);
            Assert.True(r.Passes);
            Assert.Equal(0.12, r.MinGap, 6);
            Assert.Equal("between axles", r.Worst.Part);
            Assert.Empty(r.Groundings);
            Assert.NotNull(r.WorstForward);
            Assert.NotNull(r.WorstBackward);
            Assert.Contains("OK", r.Summary());
            // The underside envelope sits a constant 120 mm above flat ground.
            Assert.True(r.UndersideEnvelope.Count >= 2);
            Assert.All(r.UndersideEnvelope.Where(u => u.Chainage > 1 && u.Chainage < 29), u => Assert.Equal(10.12, u.Level, 3));
        }

        [Fact]
        public void UndersideEnvelopeTouchesTheWorstGap()
        {
            GroundProfile crest = Crest(0.09);
            GroundClearanceResult r = GroundClearanceChecker.CheckProfile(crest, DesignVehicle.B99);
            // Its lowest point relative to the ground is the worst gap, at the crest.
            double worst = r.UndersideEnvelope.Min(u => u.Level - crest.LevelAt(u.Chainage));
            Assert.Equal(r.MinGap, worst, 2);
            (double Chainage, double Level) low = r.UndersideEnvelope.OrderBy(u => u.Level - crest.LevelAt(u.Chainage)).First();
            Assert.Equal(20, low.Chainage, 0);
            Assert.True(r.UndersideEnvelope.Count < 200); // simplified
        }

        [Fact]
        public void CrestClearanceMatchesTheGeometry()
        {
            // Wheels either side of a symmetrical crest: the chord is level, the crest stands
            // (L/2) * grade above it, so the gap between the axles is h - (L/2) * grade.
            DesignVehicle v = DesignVehicle.B99;
            foreach (double grade in new[] { 0.05, 0.07, 0.09 })
            {
                GroundClearanceResult r = GroundClearanceChecker.CheckProfile(Crest(grade), v, step: 0.02);
                double expected = 0.12 - v.Wheelbase / 2 * grade;
                Assert.Equal(expected, r.MinGap, 2);
                Assert.Equal("between axles", r.Worst.Part);
                Assert.Equal(20, r.Worst.GapChainage, 1);
                Assert.Equal(expected >= 0, r.Passes);
            }

            // B5: an 8 degree grade change (7 % each side) is the limit for the B99's 120 mm.
            Assert.True(GroundClearanceChecker.CheckProfile(Crest(Math.Tan(4 * Math.PI / 180)), v).Passes);
            GroundClearanceResult fail = GroundClearanceChecker.CheckProfile(Crest(0.09), v);
            Assert.False(fail.Passes);
            Assert.Equal(2, fail.Groundings.Count); // once each way
            Assert.Contains("GROUNDS", fail.Summary());
        }

        [Fact]
        public void RampAgainstTheApproachAngle()
        {
            // With the front wheels at the foot of a ramp, the front overhang reaches over it. The
            // underside is 120 mm up until the 10 degree line from the wheel rises above it, so the
            // closest it gets is where they meet: a gap of 0.12 (1 - grade / tan 10). A ramp steeper
            // than tan 10 = 17.6 % grounds the overhang: that is what a 10 degree approach angle means.
            // Climbing on, the rear overhang tilts into the flat behind by the same amount.
            DesignVehicle v = DesignVehicle.B99;
            double t10 = Math.Tan(10 * Math.PI / 180);
            GroundClearanceResult gentle = GroundClearanceChecker.CheckProfile(Ramp(0.15), v, step: 0.02);
            Assert.True(gentle.Passes);
            Assert.Equal(0.12 * (1 - 0.15 / t10), gentle.WorstForward!.MinGap, 2);

            GroundClearanceResult steep = GroundClearanceChecker.CheckProfile(Ramp(0.2), v);
            Assert.False(steep.Passes);
            Assert.Contains(steep.Groundings, g => g.Part == "front overhang" && g.Forward);
            Assert.Contains(steep.Groundings, g => g.Part == "rear overhang" && !g.Forward); // reversing down the same ramp

            // It grounds at the foot of the ramp.
            ClearancePosition w = steep.WorstForward!;
            Assert.InRange(w.GapChainage, 18.5, 20.5);

            // Just under the angle it passes, with less to spare the lower the vehicle sits.
            Assert.True(GroundClearanceChecker.CheckProfile(Ramp(0.16), v).Passes);
            Assert.True(GroundClearanceChecker.CheckProfile(Ramp(0.16), v, groundClearance: 0.05).MinGap < GroundClearanceChecker.CheckProfile(Ramp(0.16), v).MinGap);
        }

        [Fact]
        public void DipCatchesTheOverhangFromBothDirections()
        {
            // A gutter dip, 1 m wide, in otherwise flat ground. With a front wheel at its bottom the
            // car pitches nose down, and the level underside just ahead of that wheel meets the far
            // side of the dip as it climbs out: 80 mm deep is fine for the B85, 100 mm just grounds it.
            GroundProfile Dip(double depth) => Profile((0, 5), (10, 5), (10.5, 5 - depth), (11, 5), (21, 5));
            GroundClearanceResult shallow = GroundClearanceChecker.CheckProfile(Dip(0.08), DesignVehicle.B85, step: 0.02);
            Assert.True(shallow.Passes);
            Assert.InRange(shallow.MinGap, 0.005, 0.12);

            GroundClearanceResult deep = GroundClearanceChecker.CheckProfile(Dip(0.1), DesignVehicle.B85, step: 0.02);
            Assert.False(deep.Passes);
            Assert.Contains(deep.Groundings, g => g.Part == "front overhang" && g.Forward);
            Assert.Contains(deep.Groundings, g => g.Part == "rear overhang" && !g.Forward);
        }

        [Fact]
        public void BothDirectionsCanBeSwitchedOffAndPositionsAreOrdered()
        {
            GroundClearanceResult r = GroundClearanceChecker.CheckProfile(Crest(0.09), DesignVehicle.B99, bothDirections: false);
            Assert.Null(r.WorstBackward);
            Assert.All(r.Positions, p => Assert.True(p.Forward));
            Assert.All(r.Positions, p => Assert.True(p.FrontChainage > p.RearChainage));
            // Wheels are a wheelbase apart along the chord.
            foreach (ClearancePosition p in r.Positions.Take(50))
            {
                double chord = Math.Sqrt(Math.Pow(p.FrontChainage - p.RearChainage, 2) + Math.Pow(p.FrontLevel - p.RearLevel, 2));
                Assert.Equal(DesignVehicle.B99.Wheelbase, chord, 6);
            }

            Assert.Throws<ArgumentException>(() => GroundClearanceChecker.CheckProfile(Profile((0, 0), (2, 0)), DesignVehicle.B99));
        }

        [Fact]
        public void PlottedSectionIsReadWithItsExaggeration()
        {
            // A plot at VE 10: levels 100..101 drawn as Y 1000..1010, chainage 0..40 as X.
            var plot = new PolylineSpec { Points = new List<Point2> { new Point2(0, 1000), new Point2(20, 1010), new Point2(40, 1000) } };
            GroundProfile p = GroundClearanceChecker.ProfileFromPlot(Path2.From(plot)!, 10);
            Assert.Equal(0, p.Start, 9);
            Assert.Equal(40, p.End, 9);
            Assert.Equal(101, p.LevelAt(20), 9);
            Assert.Equal(100.5, p.LevelAt(10), 9);

            // Drawn right to left: still runs up chainage. A horizontal scale divides X.
            var reversed = new PolylineSpec { Points = new List<Point2> { new Point2(80, 0), new Point2(0, 10) } };
            GroundProfile q = GroundClearanceChecker.ProfileFromPlot(Path2.From(reversed)!, 1, horizontalScale: 2);
            Assert.Equal(0, q.Start, 9);
            Assert.Equal(40, q.End, 9);
            Assert.Equal(10, q.LevelAt(0), 9);

            var zigzag = new PolylineSpec { Points = new List<Point2> { new Point2(0, 0), new Point2(10, 0), new Point2(5, 1) } };
            Assert.Throws<ArgumentException>(() => GroundClearanceChecker.ProfileFromPlot(Path2.From(zigzag)!, 1));
        }

        [Fact]
        public void SectionDrawingUsesTheFrameAndLayers()
        {
            TurnPathConventions c = Conventions();
            GroundClearanceResult r = GroundClearanceChecker.CheckProfile(Crest(0.09), DesignVehicle.B99);
            var frame = SectionFrame.OfPlot(10, 1);
            List<DraftedEntity> drafted = GroundClearanceDrafter.DrawOnSection(r, frame, c.Layers, 0.3);
            // Two templates (one per direction), each failing: polyline + 2 wheels + tick, plus grounding ground lines and labels.
            Assert.True(drafted.Count(d => d.Group == "clearance_fail") >= 8);
            Assert.Single(drafted, d => d.Group == "clearance_envelope");
            Assert.Empty(GroundClearanceDrafter.DrawOnSection(r, frame, c.Layers, 0.3, envelope: false).Where(d => d.Group == "clearance_envelope"));
            Assert.Contains(drafted, d => d.Group == "labels" && ((TextSpec)d.Spec).Text.Contains("GROUNDS"));
            Assert.All(drafted.Where(d => d.Group == "clearance_fail"), d => Assert.Equal(c.Layers.ClearanceFail, d.Spec.Layer));
            // The template sits on the exaggerated plot: its wheel at chainage ~18.5 is drawn at Y = level * 10.
            var undersides = drafted.Where(d => d.Spec is PolylineSpec p && !p.Closed && p.Points.Count == 6).Select(d => (PolylineSpec)d.Spec).ToList();
            Assert.Equal(2, undersides.Count);
            Assert.All(undersides, u => Assert.True(u.Points.All(p => p.Y > 10 && p.Y < 25)));

            GroundClearanceResult ok = GroundClearanceChecker.CheckProfile(Crest(0.03), DesignVehicle.B99);
            List<DraftedEntity> fine = GroundClearanceDrafter.DrawOnSection(ok, frame, c.Layers, 0.3);
            Assert.DoesNotContain(fine, d => d.Group == "clearance_fail");
            Assert.All(fine.Where(d => d.Group == "clearance_template"), d => Assert.Equal(c.Layers.ClearanceCheck, d.Spec.Layer));
        }

        // ---------------------------------------------------------------- 3D

        /// <summary>A surface: flat at z = 50 for x below 20, then a ramp at the grade; nothing west of x = -5.</summary>
        private static Func<IReadOnlyList<Point2>, IReadOnlyList<double?>> RampSurface(double grade) =>
            pts => pts.Select(p => p.X < -5 ? (double?)null : 50 + Math.Max(0, p.X - 20) * grade).ToList();

        private static TurnPathResult StraightDrive(DesignVehicle v, double from = 0, double to = 40) =>
            TurnPathSimulator.Simulate(new TurnPathRequest
            {
                Vehicle = v,
                Path = new Path2(new List<Segment> { new LineSegment(new Point2(from, 0), new Point2(to, 0)) }, false),
                Reference = v.FrontAxleCentre,
            });

        [Fact]
        public void SurfaceCheckFindsTheRampOnBothSides()
        {
            DesignVehicle v = DesignVehicle.B99;
            PathClearanceResult r = GroundClearanceChecker.CheckAlongPath(StraightDrive(v), RampSurface(0.35), 0.1);
            Assert.False(r.Passes);
            Assert.NotNull(r.Worst);
            // Both overhangs ground at the foot of this ramp: the front one as it reaches out over the
            // ramp, and worse, the longer rear one as the rear wheels climb and tilt it into the flat.
            Assert.Equal("rear overhang", r.Worst!.Part);
            foreach (PathClearanceSide side in r.Sides)
            {
                Assert.NotNull(side.Worst);
                Assert.True(side.Worst!.MinGap < 0);
                // Grounds while the front overhang is over the ramp but the front wheels are still on the
                // flat; and again, more, when the rear wheels reach the foot and the rear overhang tilts into the flat.
                Assert.InRange(side.Groundings.Count, 1, 2);
                Assert.InRange(side.Groundings[0].From, 19, 21);
                Assert.InRange(side.Worst.GapPoint.X, 18.5, 20.5);
                Assert.NotNull(side.WheelPathProfile);
            }

            // Both sides see the same ramp: same gap.
            Assert.Equal(r.LeftSide.Worst!.MinGap, r.RightSide.Worst!.MinGap, 6);

            PathClearanceResult ok = GroundClearanceChecker.CheckAlongPath(StraightDrive(v), RampSurface(0.15), 0.1);
            Assert.True(ok.Passes);
            Assert.Contains("OK", ok.Summary());
        }

        [Fact]
        public void SurfaceCheckSkipsPositionsOffTheSurfaceAndSaysSo()
        {
            DesignVehicle v = DesignVehicle.B99;
            PathClearanceResult r = GroundClearanceChecker.CheckAlongPath(StraightDrive(v, -12, 10), RampSurface(0.1), 0.2);
            Assert.True(r.LeftSide.OffSurfaceCount > 0);
            Assert.Contains(r.Warnings, w => w.Contains("off the surface"));
            Assert.True(r.Passes);
        }

        [Fact]
        public void SurfacePlansAndPlotsAreDrawn()
        {
            TurnPathConventions c = Conventions();
            DesignVehicle v = DesignVehicle.B99;
            PathClearanceResult r = GroundClearanceChecker.CheckAlongPath(StraightDrive(v), RampSurface(0.35), 0.1);
            List<DraftedEntity> plan = GroundClearanceDrafter.DrawPlan(r, c.Layers, 0.3);
            Assert.True(plan.Count(d => d.Group == "clearance_fail" && d.Spec is CircleSpec) > 2);
            Assert.Contains(plan, d => d.Group == "labels" && ((TextSpec)d.Spec).Text.Contains("GROUNDS"));

            List<DraftedEntity> plots = GroundClearanceDrafter.DrawSectionPlots(r, new Point2(100, 100), 5, c.Layers, 0.3);
            Assert.Equal(2, plots.Count(d => d.Group == "clearance_section" && d.Spec is PolylineSpec)); // one ground line per side
            Assert.Equal(2, plots.Count(d => d.Group == "clearance_envelope")); // and one underside line per side
            Assert.All(r.Sides, s => Assert.True(s.UndersideEnvelope.Count >= 2));
            Assert.Equal(2, plots.Count(d => d.Group == "labels" && ((TextSpec)d.Spec).Text.Contains("wheel path")));
            Assert.True(plots.Count(d => d.Group == "clearance_fail") >= 2);
            Assert.All(plots.Select(d => d.Spec).OfType<PolylineSpec>(), p => Assert.All(p.Points, pt => Assert.True(pt.X >= 100 - v.RearOverhang - 1e-6 && pt.Y <= 100.5)));
        }

        // ---------------------------------------------------------------- tool

        [Fact]
        public void ConventionsCarryTheClearanceLayersAndSettings()
        {
            TurnPathConventions c = Conventions();
            Assert.Equal(0.12, c.Vehicle("B99").GroundClearance);
            Assert.Equal(10, c.Vehicle("B85").ApproachAngleDeg);
            Assert.Equal(0.05, c.ClearanceStep);
            Assert.Contains(c.Layers.All(), kv => kv.Key == "clearance_fail");
            Assert.True(c.LayerStyles.ContainsKey(c.Layers.ClearanceCheck));
            Assert.Equal("CC-B85", new TurnPathLayers { ClearanceCheck = "CC-{vehicle}" }.Resolve("B85").ClearanceCheck);
        }
    }
}
