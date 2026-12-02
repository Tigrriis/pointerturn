using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PointerPath.Core.Drawing;
using PointerPath.Core.Geometry;

namespace PointerPath.Core.Vehicles
{
    /// <summary>What a vehicle's legend is drawn as: its entities, and how much room they take.</summary>
    public sealed class VehicleLegendDrawing
    {
        public List<EntitySpec> Entities { get; } = new List<EntitySpec>();

        /// <summary>Across and up from the lower left corner, metres. Text is allowed for by its height, not measured.</summary>
        public double Width { get; set; }

        public double Height { get; set; }
    }

    /// <summary>
    /// A design vehicle's legend, to go on a drawing beside its turning paths: the vehicle in
    /// side view with its length, front overhang and wheelbase dimensioned, its name, and a
    /// table of the figures a turning path is drawn from (width, track, turn radius, steering
    /// angle). All in metres, from the lower left corner.
    ///
    /// The side view is a picture, not a survey: its length, overhangs, wheelbase and wheels
    /// are the vehicle's, but its height and outline are a typical car's or truck's, since the
    /// design vehicles are defined in plan.
    /// </summary>
    public static class VehicleLegend
    {
        /// <summary>The name of the block a vehicle's legend is kept as.</summary>
        public static string BlockName(DesignVehicle v) => v.Name + " legend";

        /// <summary>The rows of the table: what each is called, and its value as shown.</summary>
        public static IReadOnlyList<(string Label, string Value)> Rows(DesignVehicle v) => new[]
        {
            ("Width", Num(v.Width)),
            ("Track", Num(v.Track)),
            ("Turn radius", Num(v.MinTurnRadius)),
            ("Steering angle", SteeringAngleDeg(v).ToString("0.0", CultureInfo.InvariantCulture) + "%%d"), // %%d is the degree sign in CAD text
        };

        /// <summary>
        /// How far the front wheels turn at the minimum turn radius, degrees: the angle of a
        /// single wheel at the middle of the front axle, which is the one the turn is drawn from
        /// (turning about the pivot behind a tandem group, on the HRV).
        /// </summary>
        public static double SteeringAngleDeg(DesignVehicle v) =>
            v.SteerAngle(1 / v.RearAxleRadius(v.MinTurnRadius)) * 180 / Math.PI;

        /// <param name="layers">The layers, already resolved for the vehicle: outline and wheels go on Vehicle, dimensions and text on Labels.</param>
        /// <param name="textHeight">Height of the dimension text, metres; the table is a little larger and the name larger again.</param>
        /// <param name="origin">Where the legend's lower left corner goes.</param>
        public static VehicleLegendDrawing Draw(DesignVehicle v, TurnPathLayers layers, double textHeight, Point2 origin = default)
        {
            double h = textHeight > 0 ? textHeight : 0.3;
            double rowHeight = 1.2 * h, nameHeight = 1.8 * h, pitch = 1.75 * rowHeight;
            IReadOnlyList<(string Label, string Value)> rows = Rows(v);

            // The table: labels from the left edge, a colon, values against a right edge. Text
            // isn't measured here (that takes the drawing's font), so a letter is taken as most
            // of its height wide.
            double colonAt = 13.5 * rowHeight, tableRight = colonAt + 5.5 * rowHeight;
            double length = v.Length;
            double width = Math.Max(length, tableRight);
            double vehicleAt = (width - length) / 2; // a vehicle shorter than the table sits over its middle

            // Heights, from the ground the vehicle stands on (y = 0) down to the last row.
            double lowerDim = -(1.2 * h + 0.25);
            double lowerDimText = lowerDim - 1.5 * h;
            double nameAt = lowerDimText - 1.6 * h - nameHeight;
            double lastRow = nameAt - 0.2 * rowHeight - rows.Count * pitch;

            var drawing = new VehicleLegendDrawing();
            Point2 At(double x, double y) => new Point2(origin.X + x, origin.Y + y - lastRow);
            Point2 OnVehicle(double x, double y) => At(vehicleAt + x, y);

            void Add(EntitySpec spec, string layer)
            {
                spec.Layer = layer;
                drawing.Entities.Add(spec);
            }

            void Text(string text, double x, double y, double height, TextAlign align) =>
                Add(new TextSpec { Text = text, Position = At(x, y), Height = height, Align = align }, layers.Labels);

            // ---------------------------------------------------------------- the vehicle
            double top = SideView(v, OnVehicle, spec => Add(spec, layers.Vehicle));

            // ----------------------------------------------------------- its dimensions
            // A dimension as lines and text, so it reads the same whatever the drawing's
            // dimension style and units: the line, a tick at each end, and the length.
            void Dimension(double from, double to, double y, bool textBelow)
            {
                double tick = 0.3 * h;
                Add(new LineSpec { Start = OnVehicle(from, y), End = OnVehicle(to, y) }, layers.Labels);
                foreach (double x in new[] { from, to })
                {
                    Add(new LineSpec { Start = OnVehicle(x - tick, y - tick), End = OnVehicle(x + tick, y + tick) }, layers.Labels);
                }

                Add(new TextSpec
                {
                    Text = Num(to - from),
                    Position = OnVehicle((from + to) / 2, textBelow ? y - 1.5 * h : y + 0.5 * h),
                    Height = h,
                    Align = TextAlign.Center,
                }, layers.Labels);
            }

            void Extension(double x, double fromY, double toY) =>
                Add(new LineSpec { Start = OnVehicle(x, fromY), End = OnVehicle(x, toY) }, layers.Labels);

            // Overall length, above.
            double upperDim = top + 0.9 * h + 0.3;
            Dimension(0, length, upperDim, textBelow: false);
            Extension(0, top * 0.5, upperDim + 0.4 * h);
            Extension(length, top * 0.5, upperDim + 0.4 * h);

            // Front overhang and wheelbase, below: the front is at the left.
            double frontAxle = v.FrontOverhang, rearAxle = v.FrontOverhang + v.Wheelbase;
            Dimension(0, frontAxle, lowerDim, textBelow: true);
            Dimension(frontAxle, rearAxle, lowerDim, textBelow: true);
            Extension(0, 0.15, lowerDim - 0.4 * h);
            Extension(frontAxle, v.WheelLength / 2, lowerDim - 0.4 * h);
            Extension(rearAxle, v.WheelLength / 2, lowerDim - 0.4 * h);

            // --------------------------------------------------------- name and table
            Text(v.Name, 0, nameAt, nameHeight, TextAlign.Left);
            Text("metres", tableRight, nameAt, rowHeight, TextAlign.Right);
            for (int i = 0; i < rows.Count; i++)
            {
                double y = nameAt - 0.2 * rowHeight - (i + 1) * pitch;
                Text(rows[i].Label, 0, y, rowHeight, TextAlign.Left);
                Text(":", colonAt, y, rowHeight, TextAlign.Left);
                Text(rows[i].Value, tableRight, y, rowHeight, TextAlign.Right);
            }

            drawing.Width = width;
            drawing.Height = upperDim + 1.7 * h - lastRow;
            return drawing;
        }

        /// <summary>
        /// The vehicle from the side, front to the left, standing on y = 0 with its front at
        /// x = 0. A truck when it is 6 m or longer; otherwise a car, a wagon when it is as wide
        /// as the B99 and a sedan when it is narrower. Gives back how tall it is drawn.
        /// </summary>
        private static double SideView(DesignVehicle v, Func<double, double, Point2> at, Action<EntitySpec> add)
        {
            double wheel = v.WheelLength / 2;
            double frontAxle = v.FrontOverhang, rearGroup = v.FrontOverhang + v.Wheelbase;
            List<double> rearAxles = v.RearAxlePositions.Select(p => rearGroup + p).OrderBy(x => x).ToList();

            void Closed(IEnumerable<(double X, double Y)> points, List<double>? bulges = null) =>
                add(new PolylineSpec { Points = points.Select(p => at(p.X, p.Y)).ToList(), Bulges = bulges, Closed = true });

            void Wheel(double x)
            {
                foreach (double r in new[] { wheel, wheel * 0.58, wheel * 0.15 })
                {
                    add(new CircleSpec { Center = at(x, wheel), Radius = r });
                }
            }

            // A body outline: along the sill from the front, up and over a wheel arch at each
            // axle (half circles, bulging upwards), then back along the top from the rear.
            void Body(double sill, double arch, IEnumerable<double> axles, double endAt, IReadOnlyList<(double X, double Y)> topFromRear)
            {
                var points = new List<(double X, double Y)> { (0, sill) };
                var bulges = new List<double> { 0 };
                foreach (double axle in axles)
                {
                    points.Add((axle - arch, sill));
                    bulges.Add(-1); // a half circle, clockwise: over the wheel
                    points.Add((axle + arch, sill));
                    bulges.Add(0);
                }

                points.Add((endAt, sill));
                bulges.Add(0);
                foreach ((double X, double Y) p in topFromRear)
                {
                    points.Add(p);
                    bulges.Add(0);
                }

                Closed(points, bulges);
            }

            double height;
            if (v.Length >= 6)
            {
                // A rigid truck: a cab over the front axle, and a box body on the rest.
                double cabTop = 2.2 + 0.4 * Math.Min(1, v.Length / 8.8);
                double cab = Math.Max(1.8, frontAxle + wheel + 0.45);
                double boxFloor = v.WheelLength + 0.1, boxTop = 2.9 + 0.05 * v.Length;
                Body(0.45, wheel + 0.12, new[] { frontAxle }, cab, new[]
                {
                    (cab, cabTop), (0.55, cabTop), (0.08, cabTop - 1.05), (0.0, cabTop - 1.25),
                });
                Closed(new[] { (0.2, cabTop - 1.0), (0.62, cabTop - 0.15), (cab - 0.35, cabTop - 0.15), (cab - 0.35, cabTop - 1.0) });
                Closed(new[] { (cab + 0.12, boxFloor), (v.Length, boxFloor), (v.Length, boxTop), (cab + 0.12, boxTop) });

                // Between the axles, under the body: the tank and lockers, where there is room.
                double from = Math.Max(cab, frontAxle + wheel + 0.4), to = rearAxles[0] - wheel - 0.4;
                if (to - from > 0.8)
                {
                    Closed(new[] { (from, 0.45), (to, 0.45), (to, boxFloor - 0.12), (from, boxFloor - 0.12) });
                }

                height = boxTop;
            }
            else if (v.Width >= 1.9)
            {
                // A large wagon, as a four-wheel-drive: by how far along it each point is, and how high.
                double l = v.Length;
                Body(0.28, wheel + 0.17, new[] { frontAxle, rearGroup }, l, new[]
                {
                    (l, 1.06), (0.973 * l, 1.83), (0.946 * l, 1.94), (0.409 * l, 1.94), (0.28 * l, 1.25), (0.043 * l, 1.14), (0.0, 0.97),
                });
                Closed(new[] { (0.329 * l, 1.317), (0.417 * l, 1.789), (0.586 * l, 1.789), (0.586 * l, 1.317) });
                Closed(new[] { (0.613 * l, 1.317), (0.613 * l, 1.789), (0.78 * l, 1.789), (0.78 * l, 1.317) });
                Closed(new[] { (0.806 * l, 1.317), (0.806 * l, 1.789), (0.93 * l, 1.789), (0.944 * l, 1.317) });
                height = 1.94;
            }
            else
            {
                // A sedan: bonnet, cabin and boot.
                double l = v.Length;
                Body(0.22, wheel + 0.14, new[] { frontAxle, rearGroup }, l, new[]
                {
                    (l, 0.75), (0.977 * l, 0.97), (0.808 * l, 1.0), (0.638 * l, 1.43), (0.401 * l, 1.444), (0.232 * l, 0.97), (0.051 * l, 0.81), (0.0, 0.64),
                });
                Closed(new[] { (0.288 * l, 1.033), (0.39 * l, 1.322), (0.503 * l, 1.322), (0.503 * l, 1.033) });
                Closed(new[] { (0.531 * l, 1.033), (0.531 * l, 1.322), (0.644 * l, 1.322), (0.746 * l, 1.033) });
                height = 1.444;
            }

            Wheel(frontAxle);
            foreach (double axle in rearAxles)
            {
                Wheel(axle);
            }

            return height;
        }

        private static string Num(double metres) => metres.ToString("0.00", CultureInfo.InvariantCulture);
    }
}
