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
    /// <summary>A vehicle's legend: its side view, dimensioned, with its name and turning figures.</summary>
    public class VehicleLegendTests
    {
        private static TurnPathConventions Conventions()
        {
            TurnPathConventions c = TurnPathConventions.Load(Path.Combine(AppContext.BaseDirectory, "turn-paths.json"));
            c.RemoveVehiclesWithTrailers();
            return c;
        }

        private static List<string> Texts(VehicleLegendDrawing d) => d.Entities.OfType<TextSpec>().Select(t => t.Text).ToList();

        [Fact]
        public void TheB85LegendHasItsDimensionsNameAndFigures()
        {
            TurnPathConventions c = Conventions();
            DesignVehicle v = c.Vehicle("B85");
            TurnPathLayers layers = c.Layers.Resolve(v.Name);
            VehicleLegendDrawing d = VehicleLegend.Draw(v, layers, 0.3);
            List<string> texts = Texts(d);

            // The three dimensions of the side view: overall length, front overhang, wheelbase.
            Assert.Contains("4.91", texts);
            Assert.Contains("0.92", texts);
            Assert.Contains("2.80", texts);

            // The name, the units, and the table.
            Assert.Contains("B85", texts);
            Assert.Contains("metres", texts);
            Assert.Equal(new[] { "Width", "Track", "Turn radius", "Steering angle" }, VehicleLegend.Rows(v).Select(r => r.Label));
            Assert.Equal(new[] { "1.87", "1.57", "5.80", "33.1%%d" }, VehicleLegend.Rows(v).Select(r => r.Value));
            foreach ((string label, string value) in VehicleLegend.Rows(v))
            {
                Assert.Contains(label, texts);
                Assert.Contains(value, texts);
            }

            // The steering angle is the one the minimum turn is drawn from: the wheelbase over the rear axle's radius.
            Assert.Equal(Math.Atan(v.Wheelbase / v.RearAxleRadius(v.MinTurnRadius)) * 180 / Math.PI, VehicleLegend.SteeringAngleDeg(v), 9);

            // Outline and wheels on the vehicle layer, dimensions and text on the label layer.
            Assert.All(d.Entities.Where(e => e is CircleSpec || e is PolylineSpec), e => Assert.Equal(layers.Vehicle, e.Layer));
            Assert.All(d.Entities.Where(e => e is TextSpec || e is LineSpec), e => Assert.Equal(layers.Labels, e.Layer));
            Assert.Equal("B85 legend", VehicleLegend.BlockName(v));
        }

        [Fact]
        public void TheSideViewIsToScaleAlongTheVehicle()
        {
            TurnPathConventions c = Conventions();
            foreach (string name in new[] { "B85", "B99", "SRV", "MRV", "HRV" })
            {
                DesignVehicle v = c.Vehicle(name);
                VehicleLegendDrawing d = VehicleLegend.Draw(v, c.Layers.Resolve(v.Name), 0.3);

                // The body runs the vehicle's length, front at the left.
                List<Point2> outline = d.Entities.OfType<PolylineSpec>().SelectMany(p => p.Points).ToList();
                double front = outline.Min(p => p.X), rear = outline.Max(p => p.X);
                Assert.Equal(v.Length, rear - front, 9);

                // A wheel (tyre, rim and hub) at the front axle and at each rear axle, standing on the ground.
                List<CircleSpec> tyres = d.Entities.OfType<CircleSpec>().Where(circle => Math.Abs(circle.Radius - v.WheelLength / 2) < 1e-9).OrderBy(circle => circle.Center.X).ToList();
                Assert.Equal(1 + v.RearAxles, tyres.Count);
                Assert.Equal(3 * tyres.Count, d.Entities.OfType<CircleSpec>().Count());
                Assert.Equal(v.FrontOverhang, tyres[0].Center.X - front, 9);
                Assert.Equal(v.FrontOverhang + v.Wheelbase, tyres.Skip(1).Average(t => t.Center.X) - front, 9);
                Assert.All(tyres, t => Assert.Equal(tyres[0].Center.Y, t.Center.Y, 9));

                // Wheel arches are half circles over the wheels.
                Assert.Contains(d.Entities.OfType<PolylineSpec>(), p => p.Bulges != null && p.Bulges.Any(b => b == -1));

                // Everything is in the box the legend says it takes, from its lower left corner.
                IEnumerable<Point2> points = outline
                    .Concat(d.Entities.OfType<LineSpec>().SelectMany(l => new[] { l.Start, l.End }))
                    .Concat(d.Entities.OfType<TextSpec>().Select(t => t.Position));
                Assert.All(points, p =>
                {
                    Assert.InRange(p.X, -0.2, d.Width + 0.2);
                    Assert.InRange(p.Y, -1e-9, d.Height);
                });
                Assert.True(d.Width >= v.Length);

                // Its dimensions are the vehicle's, to the centimetre.
                List<string> texts = Texts(d);
                Assert.Contains(v.Length.ToString("0.00"), texts);
                Assert.Contains(v.FrontOverhang.ToString("0.00"), texts);
                Assert.Contains(v.Wheelbase.ToString("0.00"), texts);
            }
        }

        [Fact]
        public void TheLegendGoesWhereItIsPutAndConvertsToTheDrawingsUnits()
        {
            TurnPathConventions c = Conventions();
            DesignVehicle v = c.Vehicle("HRV");
            TurnPathLayers layers = c.Layers.Resolve(v.Name);
            VehicleLegendDrawing home = VehicleLegend.Draw(v, layers, 0.3);
            VehicleLegendDrawing moved = VehicleLegend.Draw(v, layers, 0.3, new Point2(100, 50));
            Assert.Equal(home.Entities.Count, moved.Entities.Count);
            Assert.Equal(home.Width, moved.Width, 9);
            for (int i = 0; i < home.Entities.Count; i++)
            {
                if (home.Entities[i] is TextSpec a && moved.Entities[i] is TextSpec b)
                {
                    Assert.Equal(a.Position.X + 100, b.Position.X, 9);
                    Assert.Equal(a.Position.Y + 50, b.Position.Y, 9);
                }
            }

            // In a millimetre drawing every entity is a kind that can be scaled, text heights included.
            DrawingUnits mm = DrawingUnits.Millimetres;
            List<EntitySpec> scaled = moved.Entities.Select(mm.ToDrawing).ToList();
            TextSpec name = scaled.OfType<TextSpec>().Single(t => t.Text == "HRV");
            Assert.Equal(0.3 * 1.8 * 1000, name.Height!.Value, 6);
            Assert.Equal(100000, name.Position.X, 6);

            // A larger text height makes a larger table, and a legend at least as wide.
            VehicleLegendDrawing large = VehicleLegend.Draw(c.Vehicle("B85"), layers, 0.5);
            Assert.True(large.Width > VehicleLegend.Draw(c.Vehicle("B85"), layers, 0.3).Width);
        }
    }
}
