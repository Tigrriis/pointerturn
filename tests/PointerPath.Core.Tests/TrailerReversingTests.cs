using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PointerPath.Core.Drawing;
using PointerPath.Core.Geometry;
using PointerPath.Core.Vehicles;
using Xunit;

namespace PointerPath.Core.Tests
{
    /// <summary>
    /// Reversing with trailers, with the shipped Austroads combinations. The yardstick is that
    /// driving is reversible: a reverse along a path leaves the tracks of the forward drive the
    /// other way along it.
    /// </summary>
    public class TrailerReversingTests
    {
        /// <summary>The shipped vehicles.</summary>
        private static TurnPathConventions Conventions() => TurnPathConventions.Load(Path.Combine(AppContext.BaseDirectory, "turn-paths.json"));

        private static DesignVehicle Semi() => Conventions().Vehicle("Semi 19 m");

        private static DesignVehicle BDouble() => Conventions().Vehicle("B-double 26 m");

        private static double Dist(Point2 a, Point2 b) => Segment.Dist(a, b);

        private static double AngleDiff(double a, double b) => Math.Abs(Math.Atan2(Math.Sin(a - b), Math.Cos(a - b)));

        /// <summary>A path for the rear axle, backing along +X from the origin: a straight, a turn to the left of travel, a straight.</summary>
        private static Path2 BackRoundACorner(double lead, double radius, double turnDeg, double tail)
        {
            var segments = new List<Segment>();
            var at = new Point2(lead, 0);
            if (lead > 0)
            {
                segments.Add(new LineSegment(new Point2(0, 0), at));
            }

            var arc = new ArcSegment(new Point2(lead, radius), radius, -Math.PI / 2, turnDeg * Math.PI / 180);
            segments.Add(arc);
            double h = turnDeg * Math.PI / 180;
            segments.Add(new LineSegment(arc.End, new Point2(arc.End.X + Math.Cos(h) * tail, arc.End.Y + Math.Sin(h) * tail)));
            return new Path2(segments, false);
        }

        private static double Area(TurnPathResult r)
        {
            var polygon = new List<Point2>(r.LeftBody);
            polygon.AddRange(Enumerable.Reverse(r.RightBody));
            double sum = 0;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                sum += polygon[j].X * polygon[i].Y - polygon[i].X * polygon[j].Y;
            }

            return Math.Abs(sum) / 2;
        }

        private static List<double> InLine(DesignVehicle v, double heading) => v.Trailers.Select(_ => heading).ToList();

        [Theory]
        [InlineData("Semi 19 m")]
        [InlineData("B-double 26 m")]
        public void AReverseAlongAPathIsTheDriveTheOtherWayPlayedBackwards(string vehicle)
        {
            DesignVehicle v = Conventions().Vehicle(vehicle);
            Path2 path = BackRoundACorner(12, v.RearAxleRadius(15), 90, 25);
            TurnPathResult forward = TurnPathSimulator.Simulate(new TurnPathRequest { Vehicle = v, Path = PathOps.Reverse(path), Reference = v.RearAxleCentre });
            TurnPathResult back = TurnPathSimulator.Simulate(new TurnPathRequest { Vehicle = v, Path = path, Reference = v.FrontAxleCentre, Reverse = true });

            // The rear axle is steered along the path, whatever reference point was asked for.
            Assert.True(back.Reverse);
            Assert.Equal(v.RearAxleCentre.X, back.Reference.X);
            Assert.Equal(forward.Poses.Count, back.Poses.Count);
            int last = back.Poses.Count - 1;
            for (double s = 0; s <= path.Length; s += 0.5)
            {
                // The same place, the same way round, at the same point of the path: every unit.
                VehiclePose there = back.PoseAt(s), was = forward.PoseAt(path.Length - s);
                Assert.True(Dist(there.RearAxle, was.RearAxle) < 1e-4, $"rear axle at {s}: {Dist(there.RearAxle, was.RearAxle)}");
                Assert.True(AngleDiff(there.Heading, was.Heading) < 1e-3);   // sampled either side of where a turn starts
                List<VehiclePose> towed = back.TrailerPosesAt(s), wasTowed = forward.TrailerPosesAt(path.Length - s);
                for (int t = 0; t < v.Trailers.Count; t++)
                {
                    Assert.True(Dist(towed[t].RearAxle, wasTowed[t].RearAxle) < 1e-4, $"{v.Trailers[t].Name} at {s}: {Dist(towed[t].RearAxle, wasTowed[t].RearAxle)}");
                    Assert.True(AngleDiff(towed[t].Heading, wasTowed[t].Heading) < 1e-4);
                }
            }

            // So it finishes in line at the end of the path, having folded as far as the forward drive does...
            Assert.All(back.Trailers, t => Assert.True(AngleDiff(t.Poses[last].Heading, back.Poses[last].Heading) < 1e-9));
            Assert.InRange(back.MaxArticulationDeg, forward.MaxArticulationDeg - 0.05, forward.MaxArticulationDeg + 0.05);
            Assert.InRange(back.MaxArticulationDeg, 20, 60);
            Assert.Equal(0, back.MaxPathDeviation, 9);
            Assert.Equal(0, back.EndOffset, 9);
            Assert.Equal(path.Length, back.Travelled, 9);
            Assert.True(back.WithinMinimumRadius);
            Assert.Equal(90, back.NetTurnDeg, 3);    // it turns the way the path does, facing back along it

            // ...and sweeps the same ground, with the same clearances on the same sides.
            Assert.InRange(Area(back), Area(forward) - 0.3, Area(forward) + 0.3);
            Assert.True(Area(back) > path.Length * v.Width);
            Assert.Equal(forward.WheelPaths.Count, back.WheelPaths.Count);
            PolylineSpec outline = back.ClosedOutline();
            Assert.True(outline.Closed);
            Assert.All(outline.Bulges!, b => Assert.Equal(0, b));   // square trucks: square ends

            // It starts where that needs the trailers, which 12 m of straight isn't enough to make straight: it says so.
            Assert.True(AngleDiff(back.Trailers[0].Poses[0].Heading, back.Poses[0].Heading) > 0.05);
            Assert.Contains(back.Warnings, w => w.Contains("starts folded"));
            Assert.Equal(back.Trailers.Select(t => t.Poses[0].Heading), TurnPathSimulator.TrailerHeadingsToReverse(v, path));

            // Straight back along a line: nothing folds, and nothing to report.
            TurnPathResult straight = TurnPathSimulator.Simulate(new TurnPathRequest
            {
                Vehicle = v,
                Path = new Path2(new List<Segment> { new LineSegment(new Point2(0, 0), new Point2(30, 0)) }, false),
                Reference = v.RearAxleCentre,
                Reverse = true,
            });
            Assert.Empty(straight.Warnings);
            Assert.Equal(0, straight.MaxArticulationDeg, 9);
            Assert.Equal(new Point2(30, 0), straight.Poses[straight.Poses.Count - 1].RearAxle);
            Assert.Equal(Math.PI, straight.Poses[0].Heading, 9);
            Assert.True(Dist(straight.Trailers[v.Trailers.Count - 1].Poses[0].RearAxle, new Point2(v.TowedLength, 0)) < 1e-9, "the last trailer leads the way back");
        }

        [Theory]
        [InlineData("Semi 19 m", 30)]
        [InlineData("Semi 19 m", 18)]
        [InlineData("B-double 26 m", 45)]
        public void StartedOffItsLineTheVehicleSteersTheTrailersOntoIt(string vehicle, double lead)
        {
            // Started straight, when the path needs the trailers already folding into the turn ahead.
            DesignVehicle v = Conventions().Vehicle(vehicle);
            Path2 path = BackRoundACorner(lead, v.RearAxleRadius(15), 90, 30);
            List<double> needs = TurnPathSimulator.TrailerHeadingsToReverse(v, path);
            Assert.True(AngleDiff(needs[0], Math.PI) > 0.002);

            TurnPathResult r = TurnPathSimulator.Simulate(new TurnPathRequest
            {
                Vehicle = v,
                Path = path,
                Reference = v.RearAxleCentre,
                Reverse = true,
                InitialTrailerHeadings = InLine(v, Math.PI),
            });

            // It starts where it was put, moves a step at a time, and never steers past its lock.
            int last = r.Poses.Count - 1;
            Assert.Equal(new Point2(0, 0), r.Poses[0].RearAxle);
            Assert.All(r.Trailers, t => Assert.Equal(Math.PI, t.Poses[0].Heading, 9));
            Assert.True(Dist(r.Trailers[v.Trailers.Count - 1].Poses[0].RearAxle, new Point2(v.TowedLength, 0)) < 1e-9);
            for (int i = 1; i <= last; i++)
            {
                Assert.True(Dist(r.Poses[i].RearAxle, r.Poses[i - 1].RearAxle) <= 0.02 + 1e-9);
            }

            Assert.True(r.WithinMinimumRadius, $"tightest {r.TightestRadius}");
            Assert.True(r.MaxArticulationDeg < v.MaxArticulationDeg);

            // The vehicle leaves the path to push the trailers round (the less, the more straight it had to do it in)...
            Assert.InRange(r.MaxPathDeviation, 0.1, lead < 20 ? 4.0 : 1.5);

            // ...and brings everything back: on the path, in line, where the path ends.
            Assert.DoesNotContain(r.Warnings, w => w.Contains("Reversing"));
            Assert.True(r.EndOffset < 0.05, $"end offset {r.EndOffset}");
            Assert.True(Dist(r.Poses[last].RearAxle, path.End) < 0.1, $"{Dist(r.Poses[last].RearAxle, path.End)} m from the end of the path");
            Assert.All(r.Trailers, t => Assert.True(AngleDiff(t.Poses[last].Heading, r.Poses[last].Heading) < 0.01));
            Assert.Equal(r.Chainages[last], r.Travelled);
            Assert.InRange(r.Travelled, path.Length - 0.5, path.Length + 6);

            // The trailers are rigid: every coupling stays the trailer's length from its axles.
            for (int i = 0; i <= last; i += 50)
            {
                Point2 kingpin = r.Poses[i].ToWorld(v.Hitch, 0);
                Assert.Equal(v.Trailers[0].Wheelbase, Dist(kingpin, r.Trailers[0].Poses[i].RearAxle), 9);
            }

            // A coarse step (the live preview) gives the same manoeuvre.
            TurnPathResult coarse = TurnPathSimulator.Simulate(new TurnPathRequest
            {
                Vehicle = v,
                Path = path,
                Reference = v.RearAxleCentre,
                Reverse = true,
                InitialTrailerHeadings = InLine(v, Math.PI),
                Step = 0.3,
                Tolerance = 0.005,
            });
            Assert.True(Dist(coarse.Poses[coarse.Poses.Count - 1].RearAxle, r.Poses[last].RearAxle) < 0.15);
            Assert.Equal(r.MaxPathDeviation, coarse.MaxPathDeviation, 0);
        }

        [Fact]
        public void ATrailerThatCantBeBroughtRoundSaysSo()
        {
            // Started straight on a path that turns at once: the trailer would have to be folded 30 degrees already.
            DesignVehicle v = Semi();
            Path2 path = BackRoundACorner(0, v.RearAxleRadius(15), 60, 6);
            TurnPathResult r = TurnPathSimulator.Simulate(new TurnPathRequest
            {
                Vehicle = v,
                Path = path,
                Reference = v.RearAxleCentre,
                Reverse = true,
                InitialTrailerHeadings = InLine(v, Math.PI),
            });
            Assert.Contains(r.Warnings, w => w.StartsWith("Reversing"));
            Assert.True(r.WithinMinimumRadius);
            Assert.True(r.Travelled < 3 * path.Length, "it gives up rather than circling");
            Assert.NotEmpty(r.LeftBody);

            // A lock it can't steer inside is honoured too.
            TurnPathResult wide = TurnPathSimulator.Simulate(new TurnPathRequest
            {
                Vehicle = v,
                Path = BackRoundACorner(30, v.RearAxleRadius(25), 60, 30),
                Reference = v.RearAxleCentre,
                Reverse = true,
                InitialTrailerHeadings = InLine(v, Math.PI),
                TurnRadius = 20,
            });
            Assert.True(wide.TightestRadius >= 20 - 0.001, $"tightest {wide.TightestRadius}");
            Assert.True(wide.EndOffset < 0.05);
        }

        [Theory]
        [InlineData(12.5)]
        [InlineData(15)]
        public void ASemiReversesOntoADock(double radius)
        {
            // Parked along +X at the origin; the dock is behind it and to its right, entered facing +Y.
            DesignVehicle v = Semi();
            var start = new VehiclePose(new Point2(0, 0), 0);
            var dock = new Point2(-30, -25);
            TurnPathBuilder.DriveLeg leg = TurnPathBuilder.DriveToPose(v, start, dock, Math.PI / 2, radius)!;
            Assert.True(leg.Reverse);
            Assert.True(leg.TrailersOutDeg < 0.1);

            // It swings its front out first (the driver turns left), then follows the trailer round to the right.
            Assert.StartsWith("turn left", leg.Moves[0]);
            Assert.StartsWith("turn right", leg.Moves[1]);
            Assert.InRange(Math.Abs(((ArcSegment)leg.Request.Path.Segments[0]).Sweep) * 180 / Math.PI, 5, TurnPathBuilder.MaxSwingDeg);
            Assert.True(Dist(start.RearAxle, leg.Request.Path.Start) < 1e-12);
            Assert.Equal(radius, leg.Request.TurnRadius);

            TurnPathResult r = TurnPathSimulator.Simulate(leg.Request);
            int last = r.Poses.Count - 1;
            VehiclePose tail = r.Trailers[0].Poses[last];
            Assert.True(Dist(tail.RearAxle, dock) < 0.01, $"{Dist(tail.RearAxle, dock)} m from the dock");
            Assert.True(AngleDiff(tail.Heading, Math.PI / 2) < 0.002);
            Assert.True(AngleDiff(r.Poses[last].Heading, Math.PI / 2) < 0.002);
            Assert.True(Dist(r.Poses[last].RearAxle, new Point2(dock.X, dock.Y + v.TowedLength)) < 0.01);
            Assert.Empty(r.Warnings);

            // It started straight, as it was, and never steered tighter than the radius: the turns
            // are planned with steering in hand.
            Assert.True(Dist(r.Trailers[0].Poses[0].RearAxle, new Point2(-v.TowedLength, 0)) < 1e-9);
            Assert.Equal(0, r.Trailers[0].Poses[0].Heading, 9);
            Assert.True(r.TightestRadius > radius + 0.5, $"tightest {r.TightestRadius}");
            Assert.True(r.MaxPathDeviation < 0.02);
            Assert.InRange(r.MaxArticulationDeg, 25, 55);

            // The whole combination is inside the swept path at the dock.
            var polygon = new List<Point2>(r.LeftBody);
            polygon.AddRange(Enumerable.Reverse(r.RightBody));
            Assert.True(Inside(polygon, new Point2(dock.X, dock.Y - v.Trailers[0].RearOverhang + 0.1)), "the back of the trailer");
            Assert.True(Inside(polygon, new Point2(dock.X, dock.Y + v.TowedLength + v.Wheelbase + v.FrontOverhang - 0.1)), "the front of the prime mover");
            Assert.False(Inside(polygon, new Point2(dock.X, dock.Y - v.Trailers[0].RearOverhang - 0.1)));

            // The same leg under the cursor, at the preview's step.
            leg.Request.Step = 0.25;
            leg.Request.Tolerance = 0.005;
            TurnPathResult preview = TurnPathSimulator.Simulate(leg.Request);
            Assert.True(Dist(preview.Trailers[0].Poses[preview.Poses.Count - 1].RearAxle, dock) < 0.05);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(-1)]
        public void TheAVReversesInAsTheStandardDoes(int side)
        {
            // AS 2890.2 Figure 5.10, Position 1 at 0 degrees: the AV stopped square across the dock,
            // its front 30 m along and 20.3 m out from the bay (side -1: the mirror image).
            DesignVehicle v = Conventions().Vehicle("AV");
            double heading = side > 0 ? 0 : Math.PI;
            var front = new Point2(side * 30, 20.3);
            double back = v.FrontOverhang + v.Wheelbase;
            var start = new VehiclePose(new Point2(front.X - back * Math.Cos(heading), front.Y - back * Math.Sin(heading)), heading);
            var dock = new Point2(0, v.Trailers[0].RearOverhang);   // the back of the trailer at the dock face

            TurnPathBuilder.DriveLeg leg = TurnPathBuilder.ReverseEntry(v, start, null, dock, Math.PI / 2, v.MinTurnRadius)!;
            Assert.True(leg.Reverse);
            Assert.True(leg.TrailersOutDeg < 0.1);

            // Back a little, full lock one way to jack the trailer (Position 2), full opposite lock
            // until in line (Position 3), then straight in (Position 4).
            Assert.Equal(4, leg.Moves.Count);
            Assert.StartsWith(side > 0 ? "turn left" : "turn right", leg.Moves[1]);
            Assert.StartsWith(side > 0 ? "turn right" : "turn left", leg.Moves[2]);
            var jack = (ArcSegment)leg.Request.Path.Segments[1];
            var catchUp = (ArcSegment)leg.Request.Path.Segments[2];
            Assert.Equal(v.RearAxleRadius(v.MinTurnRadius), jack.Radius, 9);       // full lock, not the planner's 0.85
            Assert.Equal(v.RearAxleRadius(v.MinTurnRadius), catchUp.Radius, 9);
            Assert.InRange(Math.Abs(jack.Sweep) * 180 / Math.PI, 35, 41);
            Assert.InRange(Math.Abs(catchUp.Sweep) * 180 / Math.PI, 125, 131);

            TurnPathResult r = TurnPathSimulator.Simulate(leg.Request);
            int last = r.Poses.Count - 1;
            VehiclePose tail = r.Trailers[0].Poses[last];
            Assert.True(Dist(tail.RearAxle, dock) < 0.01, $"{Dist(tail.RearAxle, dock)} m from the dock");
            Assert.True(AngleDiff(tail.Heading, Math.PI / 2) < 0.002);
            Assert.True(AngleDiff(r.Poses[last].Heading, Math.PI / 2) < 0.002);
            Assert.True(r.MaxPathDeviation < 0.02);
            Assert.InRange(r.MaxArticulationDeg, 48, 54);
            Assert.Empty(r.Warnings);

            // The ordinary planner keeps steering in hand, so it can't do it from here; with
            // reverse entry on, Drive can.
            Assert.Null(TurnPathBuilder.ReverseTowed(v, start, null, dock, Math.PI / 2, v.MinTurnRadius));
            TurnPathBuilder.DriveLeg viaDrive = ManoeuvrePlanner.Leg(v, start, new DriveStop { Point = new[] { dock.X, dock.Y }, HeadingDeg = 90 }, v.MinTurnRadius,
                TurnPathBuilder.DriveTurns.Arc, reverseEntry: true)!;
            Assert.Equal(leg.Moves, viaDrive.Moves);

            // A few metres closer there's no room even at full lock.
            var closer = new VehiclePose(new Point2(start.RearAxle.X - side * 4, start.RearAxle.Y), heading);
            Assert.Null(TurnPathBuilder.ReverseEntry(v, closer, null, dock, Math.PI / 2, v.MinTurnRadius));
        }

        [Fact]
        public void ABDoubleWithReverseEntryOnStillGetsToTheDock()
        {
            // One swing can't set both couplings of a B-double: reverse entry gives way to the ordinary reverse,
            // not a path that ends metres off the dock.
            DesignVehicle v = Conventions().Vehicle("B-double 26 m");
            var start = new VehiclePose(new Point2(60 - v.FrontOverhang - v.Wheelbase, 40), 0);
            var dock = new Point2(0, v.Trailers[0].RearOverhang);
            Assert.Null(TurnPathBuilder.ReverseEntry(v, start, null, dock, Math.PI / 2, v.MinTurnRadius));

            TurnPathBuilder.DriveLeg leg = ManoeuvrePlanner.Leg(v, start, new DriveStop { Point = new[] { dock.X, dock.Y }, HeadingDeg = 90 }, v.MinTurnRadius,
                TurnPathBuilder.DriveTurns.Arc, reverseEntry: true)!;
            TurnPathResult r = TurnPathSimulator.Simulate(leg.Request);
            VehiclePose tail = r.Trailers[1].Poses[r.Poses.Count - 1];
            Assert.True(Dist(tail.RearAxle, dock) < 0.05, $"{Dist(tail.RearAxle, dock)} m from the dock");
            Assert.Empty(r.Warnings);
        }

        [Fact]
        public void ReverseEntryIsForVehiclesWithTrailers()
        {
            Assert.Throws<ArgumentException>(() => TurnPathBuilder.ReverseEntry(DesignVehicle.B99, new VehiclePose(new Point2(0, 0), 0), null, new Point2(-10, -10), Math.PI / 2, 6.3));

            // A rigid vehicle ignores the option.
            DesignVehicle hrv = Conventions().Vehicle("HRV");
            var stop = new DriveStop { Point = new[] { -15.0, -15 }, HeadingDeg = 90 };
            var start = new VehiclePose(new Point2(0, 0), 0);
            Assert.Equal(ManoeuvrePlanner.Leg(hrv, start, stop, 12.5, TurnPathBuilder.DriveTurns.Arc)!.Moves,
                         ManoeuvrePlanner.Leg(hrv, start, stop, 12.5, TurnPathBuilder.DriveTurns.Arc, reverseEntry: true)!.Moves);
        }

        private static bool Inside(List<Point2> polygon, Point2 p)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                if ((polygon[i].Y > p.Y) != (polygon[j].Y > p.Y)
                    && p.X < (polygon[j].X - polygon[i].X) * (p.Y - polygon[i].Y) / (polygon[j].Y - polygon[i].Y) + polygon[i].X)
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        [Fact]
        public void ABDoubleSwingsOutAndBackToSetBothTrailersUp()
        {
            DesignVehicle v = BDouble();
            var start = new VehiclePose(new Point2(0, 0), 0);
            var dock = new Point2(-40, -40);
            TurnPathBuilder.DriveLeg leg = TurnPathBuilder.DriveToPose(v, start, dock, Math.PI / 2, 12.5)!;
            Assert.True(leg.Reverse);
            Assert.True(leg.Moves.Count(m => m.StartsWith("turn")) >= 3, string.Join(", ", leg.Moves));
            Assert.True(leg.TrailersOutDeg < TurnPathBuilder.MaxTrailersOutDeg);

            TurnPathResult r = TurnPathSimulator.Simulate(leg.Request);
            int last = r.Poses.Count - 1;
            Assert.Equal(2, r.Trailers.Count);
            Assert.True(Dist(r.Trailers[1].Poses[last].RearAxle, dock) < 0.03, $"{Dist(r.Trailers[1].Poses[last].RearAxle, dock)} m from the dock");
            Assert.All(r.Trailers, t => Assert.True(AngleDiff(t.Poses[last].Heading, Math.PI / 2) < 0.01));
            Assert.True(AngleDiff(r.Poses[last].Heading, Math.PI / 2) < 0.01);
            Assert.True(r.WithinMinimumRadius);
            Assert.True(r.MaxArticulationDeg < v.MaxArticulationDeg);
            Assert.DoesNotContain(r.Warnings, w => w.Contains("Reversing"));
            Assert.All(r.Trailers, t => Assert.Equal(0, t.Poses[0].Heading, 9));
        }

        [Theory]
        [InlineData("Semi 19 m", -60, -30)]
        [InlineData("B-double 26 m", -90, -45)]
        public void OntoAHeadingItBacksUpInLineThenPivots(string vehicle, double x, double y)
        {
            // A bay a long way behind and to the right, entered facing +Y: there is a straight to back down first.
            DesignVehicle v = Conventions().Vehicle(vehicle);
            var start = new VehiclePose(new Point2(0, 0), 0);
            var dock = new Point2(x, y);
            TurnPathBuilder.DriveLeg leg = TurnPathBuilder.DriveToPose(v, start, dock, Math.PI / 2, 12.5)!;
            Assert.True(leg.Reverse);

            // The path: a turn, a straight, and last a swing away from the turn and the turn itself.
            IReadOnlyList<Segment> segments = leg.Request.Path.Segments;
            int line = Enumerable.Range(0, segments.Count).Last(i => segments[i] is LineSegment);
            Assert.True(segments[line].Length > 10, "a straight to back down");
            Assert.InRange(segments.Count - 1 - line, 2, 3);
            var swing = (ArcSegment)segments[segments.Count - 2];
            var round = (ArcSegment)segments[segments.Count - 1];
            Assert.True(Math.Sign(swing.Sweep) != Math.Sign(round.Sweep), "it swings its front out the other way first");
            Assert.True(Math.Abs(round.Sweep) > Math.Abs(swing.Sweep));
            Assert.StartsWith("turn right", leg.Moves[leg.Moves.Count - 1]);   // as the driver sees it, backing

            TurnPathResult r = TurnPathSimulator.Simulate(leg.Request);
            int last = r.Poses.Count - 1;
            double Fold(double chainage) => Math.Abs(Math.IEEERemainder(r.PoseAt(chainage).Heading - r.TrailerPosesAt(chainage)[0].Heading, 2 * Math.PI)) * 180 / Math.PI;
            double straightFrom = segments.Take(line).Sum(g => g.Length), straightTo = straightFrom + segments[line].Length;

            // Down the straight the combination is in line, not drifting out ready for the turn.
            Assert.True(Fold(straightFrom + 0.5) < 1, $"fold at the start of the straight {Fold(straightFrom + 0.5)}");
            Assert.True(Fold((straightFrom + straightTo) / 2) < 0.5);
            Assert.True(Fold(straightTo - 0.5) < 1, $"fold at the end of the straight {Fold(straightTo - 0.5)}");

            // Then it folds, sharply and all at once, and that is the sharpest of the whole leg.
            Assert.True(r.Chainages[r.SharpestFoldAt] > straightTo, "folded the most in the pivot");
            Assert.InRange(r.MaxArticulationDeg, 30, 60);
            Assert.True(r.MaxArticulationDeg < v.MaxArticulationDeg);

            // The trailer pivots: from the end of the straight its axles turn tighter than the vehicle
            // pushing them, and don't go as far.
            double Travel(List<VehiclePose> poses)
            {
                double sum = 0;
                for (int i = 1; i < poses.Count; i++)
                {
                    if (r.Chainages[i - 1] >= straightTo)
                    {
                        sum += Dist(poses[i - 1].RearAxle, poses[i].RearAxle);
                    }
                }

                return sum;
            }

            TrailerTrack lastTrailer = r.Trailers[v.Trailers.Count - 1];
            Assert.True(Travel(lastTrailer.Poses) < 0.93 * Travel(r.Poses), $"trailer {Travel(lastTrailer.Poses)} m, vehicle {Travel(r.Poses)} m");
            if (v.Trailers.Count == 1)
            {
                double tightest = 1 / lastTrailer.Curvatures.Max(k => Math.Abs(k));
                Assert.True(tightest < 0.9 * v.RearAxleRadius(12.5) / TurnPathBuilder.ReverseTowedLock, $"the trailer's axles turn on {tightest} m");
            }

            // And it finishes on the bay, in line, without steering past its lock.
            VehiclePose tail = r.Trailers[v.Trailers.Count - 1].Poses[last];
            Assert.True(Dist(tail.RearAxle, dock) < 0.03, $"{Dist(tail.RearAxle, dock)} m from the bay");
            Assert.True(AngleDiff(tail.Heading, Math.PI / 2) < 0.005);
            Assert.True(AngleDiff(r.Poses[last].Heading, Math.PI / 2) < 0.005);
            Assert.True(r.WithinMinimumRadius);
            Assert.DoesNotContain(r.Warnings, w => w.Contains("Reversing"));

            // The drawing shows it mid-pivot as well as at each end: a forward leg has no such outline.
            var style = new TurnPathStyle { Layers = new TurnPathLayers(), Draw = new TurnPathDrawOptions { Vehicle = true } };
            Assert.Contains(TurnPathDrafter.Draw(r, style), d => d.Group == "vehicle_intermediate");
            TurnPathResult forward = TurnPathSimulator.Simulate(TurnPathBuilder.DriveTo(v, start, new Point2(40, 25))!.Request);
            Assert.DoesNotContain(TurnPathDrafter.Draw(forward, style), d => d.Group == "vehicle_intermediate");
        }

        [Fact]
        public void AClickBehindTheTrailerReversesItThere()
        {
            DesignVehicle v = Semi();
            var start = new VehiclePose(new Point2(0, 0), 0);
            double reach = v.TowedLength;
            Assert.Equal(9.3, reach, 9);   // kingpin 0.2 m ahead of the drive axles, trailer axles 9.5 m behind it
            Assert.Equal(new Point2(-reach, 0), Assert.Single(v.TrailerPoses(start, null)).RearAxle);
            VehiclePose folded = Assert.Single(v.TrailerPoses(start, new[] { Math.PI / 2 }));
            Assert.True(Dist(folded.RearAxle, new Point2(v.Hitch, -9.5)) < 1e-9);
            Assert.Equal(0, DesignVehicle.B99.TowedLength);

            // Straight back: the trailer's axles go to the click, so the vehicle backs up that far less its trailer.
            TurnPathBuilder.DriveLeg back = TurnPathBuilder.DriveTo(v, start, new Point2(-30, 0))!;
            Assert.True(back.Reverse);
            Assert.Equal(30 - reach, back.Length, 9);
            Assert.Equal(new[] { $"{30 - reach:0.0} m straight" }, back.Moves);
            TurnPathResult r = TurnPathSimulator.Simulate(back.Request);
            Assert.True(Dist(r.Trailers[0].Poses[r.Poses.Count - 1].RearAxle, new Point2(-30, 0)) < 1e-9);

            // Behind and to one side: a swing, a turn, and the trailer arrives in line with the vehicle.
            foreach (TurnPathBuilder.DriveTurns turns in new[] { TurnPathBuilder.DriveTurns.Arc, TurnPathBuilder.DriveTurns.Corner })
            {
                var target = new Point2(-40, -12);
                TurnPathBuilder.DriveLeg leg = TurnPathBuilder.DriveTo(v, start, target, 12.5, turns: turns)!;
                Assert.True(leg.Reverse);
                TurnPathResult to = TurnPathSimulator.Simulate(leg.Request);
                int last = to.Poses.Count - 1;
                Assert.True(Dist(to.Trailers[0].Poses[last].RearAxle, target) < 0.01, $"{turns}: {Dist(to.Trailers[0].Poses[last].RearAxle, target)}");
                Assert.True(AngleDiff(to.Trailers[0].Poses[last].Heading, to.Poses[last].Heading) < 0.002);
                Assert.Empty(to.Warnings);
            }

            // Ahead of the trailer's axles is not behind: alongside the trailer it drives forwards or not at all.
            Assert.False(TurnPathBuilder.DriveTo(v, start, new Point2(25, 4))!.Reverse);
            TurnPathBuilder.DriveLeg? alongside = TurnPathBuilder.DriveTo(v, start, new Point2(-5, 3));
            Assert.True(alongside == null || !alongside.Reverse);

            // Too close to line up on, or with the trailer folded right round the wrong way: no leg.
            Assert.Null(TurnPathBuilder.DriveTo(v, start, new Point2(-12, -6)));
            Assert.Null(TurnPathBuilder.DriveToPose(v, start, new Point2(-30, -25), Math.PI / 2, 12.5, reverse: true, trailerHeadings: new[] { 60 * Math.PI / 180 }));
            Assert.Throws<ArgumentException>(() => TurnPathBuilder.DriveTo(v, start, new Point2(-30, 0), 4));
            Assert.Throws<ArgumentException>(() => TurnPathBuilder.ReverseTowed(DesignVehicle.B99, start, null, new Point2(-30, 0), null, 6.3));

            // A rigid vehicle is driven as it always was.
            TurnPathBuilder.DriveLeg car = TurnPathBuilder.DriveTo(DesignVehicle.B99, start, new Point2(-12, 2))!;
            Assert.True(car.Reverse);
            Assert.Null(car.Request.TurnRadius);
        }

        [Fact]
        public void ADriveGoesForwardsThenReversesWithTheTrailerAsItWasLeft()
        {
            TurnPathConventions c = Conventions();
            var r = new ManoeuvreRecord
            {
                Vehicle = "Semi 19 m",
                Mode = "drive",
                Start = new[] { 0.0, 0 },
                HeadingDeg = 0,
                Radius = 12.5,
                // Pull forward swinging left, then back onto a dock behind and to the right, facing +Y.
                Stops =
                {
                    new DriveStop { Point = new[] { 30.0, 6 } },
                    new DriveStop { Point = new[] { -10.0, -30 }, HeadingDeg = 90 },
                },
            };
            ManoeuvrePlan plan = ManoeuvrePlanner.Plan(r, c);
            Assert.Equal(2, plan.Legs.Count);
            TurnPathResult first = plan.Legs[0].Result, second = plan.Legs[1].Result;
            Assert.False(first.Reverse);
            Assert.True(second.Reverse);
            Assert.StartsWith("reverse, turn", plan.Legs[1].Description);

            // The reverse starts exactly where the forward leg stopped, trailer still folded.
            int end = first.Poses.Count - 1;
            Assert.True(Dist(first.Poses[end].RearAxle, second.Poses[0].RearAxle) < 1e-9);
            Assert.True(AngleDiff(first.Poses[end].Heading, second.Poses[0].Heading) < 1e-9);
            Assert.True(Dist(first.Trailers[0].Poses[end].RearAxle, second.Trailers[0].Poses[0].RearAxle) < 1e-6);
            Assert.True(AngleDiff(first.Trailers[0].Poses[end].Heading, second.Poses[0].Heading) > 0.05, "the forward leg leaves the trailer folded");

            // And puts the trailer's axles on the dock, in line.
            int last = second.Poses.Count - 1;
            Assert.True(Dist(second.Trailers[0].Poses[last].RearAxle, new Point2(-10, -30)) < 0.02, $"{Dist(second.Trailers[0].Poses[last].RearAxle, new Point2(-10, -30))}");
            Assert.True(AngleDiff(second.Poses[last].Heading, Math.PI / 2) < 0.005);
            Assert.DoesNotContain(plan.Warnings, w => w.Contains("Reversing"));

            // Both legs are drawn, the vehicle and trailer at the end of each.
            List<DraftedEntity> drafted = ManoeuvrePlanner.Draft(plan, r, c);
            Assert.True(drafted.Count(d => d.Spec is CircleSpec) >= 3, "a kingpin at the start, and at the end of each leg");
            Assert.Contains(drafted, d => d.Group == "swept_path");

            // It survives being saved and drawn again.
            ManoeuvreRecord again = ManoeuvreRecord.FromJson(r.ToJson());
            ManoeuvrePlan replanned = ManoeuvrePlanner.Plan(again, c);
            Assert.True(Dist(replanned.Legs[1].Result.Poses[last].RearAxle, second.Poses[last].RearAxle) < 1e-9);

            // Somewhere the trailer can't be lined up on from here says why.
            r.Stops.Add(new DriveStop { Point = new[] { -13.0, -36 } });
            var ex = Assert.Throws<ArgumentException>(() => ManoeuvrePlanner.Plan(r, c));
            Assert.Contains("last trailer", ex.Message);

            // Following a line in reverse: the trailer starts where the line needs it.
            var follow = new ManoeuvreRecord { Vehicle = "Semi 19 m", Mode = "follow", FollowHandle = "1", Reverse = true, Reference = "rear_axle" };
            ManoeuvrePlan followed = ManoeuvrePlanner.Plan(follow, c, _ => new LineSpec { Start = new Point2(0, 0), End = new Point2(30, 0) });
            TurnPathResult line = Assert.Single(followed.Legs).Result;
            Assert.True(line.Reverse);
            Assert.Empty(followed.Warnings);
            Assert.True(Dist(line.Trailers[0].Poses[line.Poses.Count - 1].RearAxle, new Point2(30 + 9.3, 0)) < 1e-9);

            // The solver is still for rigid vehicles.
            var solve = new ManoeuvreRecord { Vehicle = "Semi 19 m", Mode = "solve", Start = new[] { 0.0, 0 }, Target = new[] { 0.0, 5 }, TargetHeadingDeg = 180, Radius = 12.5 };
            Assert.Contains("rigid vehicles", Assert.Throws<ArgumentException>(() => ManoeuvrePlanner.Solve(solve, c, (min, max) => new List<Obstruction>())).Message);
            Assert.DoesNotContain("forwards only", c.Describe());
        }
    }
}
