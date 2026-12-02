using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using PointerPath.Core.Drawing;

namespace PointerPath.Core.Vehicles
{
    /// <summary>
    /// A trailer towed behind a design vehicle or behind another trailer: a semi-trailer on a
    /// fifth wheel, or a dolly on a drawbar. Dimensions in metres.
    /// </summary>
    public sealed class TrailerUnit
    {
        public string Name { get; set; } = "trailer";

        public double Width { get; set; }

        /// <summary>From the coupling (kingpin, or the eye of a drawbar) back to the centre of the trailer's axle group.</summary>
        public double Wheelbase { get; set; }

        /// <summary>
        /// How far the body reaches ahead of the coupling: the kingpin's setback from the front of a
        /// semi-trailer. Negative when the body starts behind the coupling (a dolly on a drawbar).
        /// </summary>
        public double FrontOverhang { get; set; }

        /// <summary>From the centre of the axle group to the rear of the body.</summary>
        public double RearOverhang { get; set; }

        /// <summary>
        /// Where the next trailer couples on, measured forward from the centre of this trailer's axle
        /// group (negative: behind it). Only used when another trailer follows.
        /// </summary>
        public double Hitch { get; set; }

        /// <summary>Distance between the wheel centres across an axle. 0: taken as the width less 0.4 m.</summary>
        public double Track { get; set; }

        /// <summary>Axles in the group (drawn, and their wheel paths; the trailer pivots about the group's centre).</summary>
        public int Axles { get; set; } = 1;

        /// <summary>Distance between the axles of the group.</summary>
        public double AxleSpacing { get; set; } = 1.3;

        /// <summary>Overall length of the trailer's body: front to rear.</summary>
        [JsonIgnore]
        public double Length => FrontOverhang + Wheelbase + RearOverhang;

        /// <summary>
        /// The trailer as a body in its own frame: origin at the centre of its axle group, X forward,
        /// so its "front axle" is the coupling. Square cornered.
        /// </summary>
        internal DesignVehicle Body() => new DesignVehicle
        {
            Name = Name,
            Length = Length,
            Width = Width,
            Wheelbase = Wheelbase,
            FrontOverhang = FrontOverhang,
            RearOverhang = RearOverhang,
            EffectiveFrontOverhang = FrontOverhang,
            EffectiveRearOverhang = RearOverhang,
            EffectiveWidth = Width,
            Track = Track > 0 ? Track : Math.Max(0.1, Width - 0.4),
            RearAxles = Math.Max(1, Axles),
            AxleSpacing = AxleSpacing,
            MinTurnRadius = double.MaxValue,
        };

        public TrailerUnit Clone() => (TrailerUnit)MemberwiseClone();
    }

    /// <summary>
    /// Trailers: a design vehicle can tow them (a prime mover and semi-trailer, a B-double). Each
    /// follows the unit ahead the way a vehicle's rear axle follows its front: its axle group can't
    /// slip sideways, so it is dragged round behind its coupling and cuts inside the path of the
    /// unit ahead (off-tracking).
    /// </summary>
    public sealed partial class DesignVehicle
    {
        /// <summary>
        /// Where a trailer couples on (the fifth wheel, or a tow coupling), measured forward from
        /// the rear axle; negative when it is behind the axle. With a group of rear axles, measure
        /// everything from the centre of the group.
        /// </summary>
        public double Hitch { get; set; }

        /// <summary>The trailers towed, front to back. Empty for a rigid vehicle.</summary>
        public List<TrailerUnit> Trailers { get; set; } = new List<TrailerUnit>();

        /// <summary>
        /// The sharpest angle allowed between two coupled units, degrees. Austroads AP-G34-23
        /// Section 3.5: 70 degrees. A manoeuvre that folds the vehicle further is flagged.
        /// </summary>
        public double MaxArticulationDeg { get; set; } = 70;

        /// <summary>Axles in the rear group (drawn, and their wheel paths; the vehicle pivots about the group's centre).</summary>
        public int RearAxles { get; set; } = 1;

        /// <summary>Distance between the axles of a group.</summary>
        public double AxleSpacing { get; set; } = 1.3;

        /// <summary>
        /// Distance between the wheel centres of the rear axles, when it differs from the front
        /// (dual tyres sit further in). 0: the same as <see cref="Track"/>.
        /// </summary>
        public double RearTrack { get; set; }

        /// <summary>The track of the rear axle group.</summary>
        [JsonIgnore]
        public double RearTrackWidth => RearTrack > 0 ? RearTrack : Track;

        /// <summary>Where the axles of the rear group are, along the vehicle from the group's centre.</summary>
        [JsonIgnore]
        public IReadOnlyList<double> RearAxlePositions
        {
            get
            {
                int n = Math.Max(1, RearAxles);
                var xs = new List<double>(n);
                for (int i = 0; i < n; i++)
                {
                    xs.Add((i - (n - 1) / 2.0) * AxleSpacing);
                }

                return xs;
            }
        }

        [JsonIgnore]
        public bool IsArticulated => Trailers.Count > 0;

        /// <summary>
        /// Overall length with any trailers straight behind: from the front of the vehicle to the
        /// rearmost point of the combination.
        /// </summary>
        [JsonIgnore]
        public double OverallLength
        {
            get
            {
                double front = Wheelbase + FrontOverhang, rear = -RearOverhang;
                double coupling = Hitch;      // X of the coupling the next trailer hangs on, in the vehicle's frame
                foreach (TrailerUnit t in Trailers)
                {
                    double axle = coupling - t.Wheelbase;
                    rear = Math.Min(rear, axle - t.RearOverhang);
                    front = Math.Max(front, coupling + t.FrontOverhang);
                    coupling = axle + t.Hitch;
                }

                return front - rear;
            }
        }

        /// <summary>
        /// Where each trailer sits with the whole vehicle in a straight line: the pose of each
        /// trailer's axle group behind the vehicle at <paramref name="pose"/>.
        /// </summary>
        public List<VehiclePose> StraightTrailerPoses(VehiclePose pose)
        {
            var poses = new List<VehiclePose>();
            double coupling = Hitch;
            foreach (TrailerUnit t in Trailers)
            {
                double axle = coupling - t.Wheelbase;
                poses.Add(new VehiclePose(pose.ToWorld(axle, 0), pose.Heading));
                coupling = axle + t.Hitch;
            }

            return poses;
        }

        /// <summary>
        /// Where each trailer's axle group is, front to back, with the vehicle at <paramref name="pose"/>
        /// and the trailers facing <paramref name="headings"/> (radians; null, or a trailer left out:
        /// straight behind the unit in front).
        /// </summary>
        public List<VehiclePose> TrailerPoses(VehiclePose pose, IReadOnlyList<double>? headings)
        {
            var poses = new List<VehiclePose>();
            VehiclePose towing = pose;
            double hitch = Hitch;
            for (int t = 0; t < Trailers.Count; t++)
            {
                double heading = headings != null && t < headings.Count ? headings[t] : towing.Heading;
                Point2 coupling = towing.ToWorld(hitch, 0);
                towing = new VehiclePose(new Point2(coupling.X - Trailers[t].Wheelbase * Math.Cos(heading), coupling.Y - Trailers[t].Wheelbase * Math.Sin(heading)), heading);
                poses.Add(towing);
                hitch = Trailers[t].Hitch;
            }

            return poses;
        }

        /// <summary>From the vehicle's rear axle back to the last trailer's axle group, with the combination straight. 0 for a rigid vehicle.</summary>
        [JsonIgnore]
        public double TowedLength
        {
            get
            {
                double length = 0, hitch = Hitch;
                foreach (TrailerUnit t in Trailers)
                {
                    length += t.Wheelbase - hitch;
                    hitch = t.Hitch;
                }

                return length;
            }
        }

        /// <summary>
        /// Fills in what a truck's definition can leave out: the effective overhangs and width (a
        /// square-cornered body sweeps with its real corners).
        /// </summary>
        public void FillDefaults()
        {
            if (EffectiveWidth <= 0)
            {
                EffectiveWidth = Width;
            }

            if (EffectiveFrontOverhang <= 0)
            {
                EffectiveFrontOverhang = FrontOverhang;
            }

            if (EffectiveRearOverhang <= 0)
            {
                EffectiveRearOverhang = RearOverhang;
            }

            for (int i = 0; i < Trailers.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(Trailers[i].Name) || Trailers[i].Name == "trailer")
                {
                    Trailers[i].Name = Trailers.Count == 1 ? "trailer" : $"trailer {i + 1}";
                }
            }
        }
    }

    /// <summary>
    /// A design vehicle for swept path (turning path) analysis. Dimensions in metres.
    ///
    /// The vehicle frame used throughout: origin at the centre of the rear axle, X forward,
    /// Y to the left. The swept path is traced by the body's *effective* extremities
    /// (AS/NZS 2890.1:2004 Figures B1 and B2, "relevant longitudinal dimensions that affect
    /// swept path"): the rounded front and rear corners reach the effective overhangs at the
    /// effective width, and the overall overhangs only at the centreline. A truck's square body
    /// has effective dimensions equal to its real ones.
    /// </summary>
    public sealed partial class DesignVehicle
    {
        public string Name { get; set; } = "";

        public string? Description { get; set; }

        /// <summary>Overall length.</summary>
        public double Length { get; set; }

        /// <summary>Overall width of the body (sides).</summary>
        public double Width { get; set; }

        public double Wheelbase { get; set; }

        /// <summary>
        /// The wheelbase the vehicle turns as, when it is longer than <see cref="Wheelbase"/>; 0 (or
        /// anything shorter) means the wheelbase. A tandem rear group scrubs round a turn instead of
        /// rolling, and turns about a point a little behind the centre of the group: the HRV's
        /// swept paths only match AS 2890.2 Figure 5.3 past 90 degrees with it. Poses stay at the
        /// centre of the group; the vehicle pivots <see cref="PivotBehind"/> behind it.
        /// </summary>
        public double TurningWheelbase { get; set; }

        /// <summary>How far behind the centre of the rear axle group the vehicle turns about (0 for a single axle).</summary>
        [JsonIgnore]
        public double PivotBehind => Math.Max(0, TurningWheelbase - Wheelbase);

        /// <summary>Front axle to the front of the vehicle (overall).</summary>
        public double FrontOverhang { get; set; }

        /// <summary>Rear axle to the rear of the vehicle (overall).</summary>
        public double RearOverhang { get; set; }

        /// <summary>Front axle to the effective front corners.</summary>
        public double EffectiveFrontOverhang { get; set; }

        /// <summary>Rear axle to the effective rear corners.</summary>
        public double EffectiveRearOverhang { get; set; }

        /// <summary>Width across the effective corners.</summary>
        public double EffectiveWidth { get; set; }

        /// <summary>Distance between the wheel centres across an axle (for wheel paths and the turn radius).</summary>
        public double Track { get; set; }

        /// <summary>
        /// Minimum turn radius, measured at the front axle on the outside of the turn: to the
        /// centre of the outer front wheel unless <see cref="RadiusToTyreEdge"/> or
        /// <see cref="RadiusToBodySide"/> says otherwise (AS/NZS 2890.1 Paragraph B3.1).
        /// </summary>
        public double MinTurnRadius { get; set; }

        /// <summary>
        /// The turn radius is measured to the outside edge of the outer front tyre, as AS 2890.2
        /// defines its design turning radius (Clause 1.4.22), instead of to the centre of the wheel.
        /// </summary>
        public bool RadiusToTyreEdge { get; set; }

        /// <summary>
        /// The turn radius is measured to the outside of the body at the front axle (half the width
        /// out from the centreline). AS/NZS 2890.1's swept path templates for the B85 and B99
        /// (Figures B3 to B6) are drawn this way: the car's outer side is the nominated radius from
        /// the centre of the turn, and the swept paths only match the figures when it is.
        /// </summary>
        public bool RadiusToBodySide { get; set; }

        /// <summary>How far from the centreline the point at the front axle is that the turn radius is measured to.</summary>
        [JsonIgnore]
        public double OuterWheelOffset => RadiusToBodySide ? Width / 2 : Track / 2 + (RadiusToTyreEdge ? WheelWidth / 2 : 0);

        /// <summary>Manoeuvring clearance added on the inside of the turn (m).</summary>
        public double ClearanceInside { get; set; } = 0.3;

        /// <summary>Manoeuvring (and, for B99, circulation) clearance added on the outside of the turn (m).</summary>
        public double ClearanceOutside { get; set; } = 0.3;

        /// <summary>Minimum ground clearance under the body between the axles (m); AS/NZS 2890.1 B5: 120 mm, fully loaded.</summary>
        public double GroundClearance { get; set; } = 0.12;

        /// <summary>Angle of the underside ahead of the front axle, degrees above the chassis line (B5: 10 degrees).</summary>
        public double ApproachAngleDeg { get; set; } = 10;

        /// <summary>Angle of the underside behind the rear axle, degrees above the chassis line (B5: 10 degrees).</summary>
        public double DepartureAngleDeg { get; set; } = 10;

        /// <summary>
        /// How far behind the rearmost axle the underside stays at the ground clearance before it
        /// rises at the departure angle (m): AS 2890.2 Figure A1, 1.0 m for its trucks. 0 for a car,
        /// whose underside follows AS/NZS 2890.1 Figure C1 instead: see <see cref="UndersideTemplate"/>.
        /// </summary>
        public double DepartureFlat { get; set; }

        /// <summary>Length of a drawn wheel (tyre footprint), for the vehicle outline.</summary>
        public double WheelLength { get; set; } = 0.65;

        public double WheelWidth { get; set; } = 0.22;

        [JsonIgnore]
        public double FrontOverhangRounding => Math.Max(0, FrontOverhang - EffectiveFrontOverhang);

        [JsonIgnore]
        public double RearOverhangRounding => Math.Max(0, RearOverhang - EffectiveRearOverhang);

        /// <summary>
        /// Length of the corner rounding: how far behind the effective corner the side reaches full
        /// width. The standard doesn't dimension it; a quarter metre on a B99 reads like its figures.
        /// </summary>
        [JsonIgnore]
        public double CornerLength => Math.Min(0.3, Math.Max(0.05, 0.25 * Wheelbase / 3.05));

        /// <summary>Half the difference between the overall and effective widths: how far each corner is set in.</summary>
        [JsonIgnore]
        public double CornerInset => Math.Max(0, (Width - EffectiveWidth) / 2);

        /// <summary>
        /// Radius of the corner arc that is tangent to the side and passes through the effective
        /// corner (0 when the corners aren't set in).
        /// </summary>
        [JsonIgnore]
        public double CornerRadius
        {
            get
            {
                double c = CornerLength, d = CornerInset;
                return d < 1e-9 ? 0 : (c * c + d * d) / (2 * d);
            }
        }

        /// <summary>Angle swept by a corner arc, radians.</summary>
        [JsonIgnore]
        public double CornerSweep => CornerInset < 1e-9 ? 0 : 2 * Math.Atan2(CornerInset, CornerLength);

        /// <summary>
        /// AS/NZS 2890.1:2004 Figure B1: the 99.8th percentile car. As on the standard's cars, the
        /// front overhang is the shorter and the front is the rounder end.
        /// </summary>
        public static DesignVehicle B99 => new DesignVehicle
        {
            Name = "B99",
            Description = "AS/NZS 2890.1:2004 Figure B1, 99.8th percentile car (5.2 x 1.94 m)",
            Length = 5.2,
            Width = 1.94,
            Wheelbase = 3.05,
            FrontOverhang = 0.95,
            RearOverhang = 1.2,
            EffectiveFrontOverhang = 0.8,
            EffectiveRearOverhang = 1.15,
            EffectiveWidth = 1.84,
            Track = 1.62,
            MinTurnRadius = 6.3,
            RadiusToBodySide = true,
            ClearanceInside = 0.3,
            ClearanceOutside = 0.6,
        };

        /// <summary>AS/NZS 2890.1:2004 Figure B2: the 85th percentile car.</summary>
        public static DesignVehicle B85 => new DesignVehicle
        {
            Name = "B85",
            Description = "AS/NZS 2890.1:2004 Figure B2, 85th percentile car (4.91 x 1.87 m)",
            Length = 4.91,
            Width = 1.87,
            Wheelbase = 2.8,
            FrontOverhang = 0.92,
            RearOverhang = 1.19,
            EffectiveFrontOverhang = 0.75,
            EffectiveRearOverhang = 1.1,
            EffectiveWidth = 1.77,
            Track = 1.57,
            MinTurnRadius = 5.8,
            RadiusToBodySide = true,
            ClearanceInside = 0.3,
            ClearanceOutside = 0.3,
        };

        public static IReadOnlyList<DesignVehicle> Standard => new[] { B99, B85 };

        /// <summary>
        /// The underside of the vehicle for the ground clearance check, in the chassis frame: X along
        /// the vehicle from the rear axle (the centre of a rear group), Z up from the line through the
        /// wheel contact points. From the rear extremity to the front extremity, with a point where
        /// the slope over an overhang begins.
        ///
        /// A car (no <see cref="DepartureFlat"/>) is AS/NZS 2890.1 Figure C1: level at the ground
        /// clearance between and beyond the axles, until the line through a wheel's contact point at
        /// the departure (rear) or approach (front) angle rises above it; from there the underside is
        /// that line. The angles are measured from the ground, as departure and approach angles are,
        /// so at a 10 degree angle the underside starts rising 0.68 m beyond the axle.
        ///
        /// A truck is AS 2890.2 Figure A1: level for <see cref="DepartureFlat"/> behind its rearmost
        /// axle and then rising at the departure angle; the figure gives no approach angle (0 is
        /// level to the front).
        /// </summary>
        public (double X, double Z)[] UndersideTemplate(double? groundClearance = null)
        {
            double h = groundClearance ?? GroundClearance;
            double tanDeparture = Math.Tan(DepartureAngleDeg * Math.PI / 180), tanApproach = Math.Tan(ApproachAngleDeg * Math.PI / 180);
            var points = new List<(double X, double Z)>();

            // ------------------------------------------------------------------- the rear
            double rearmost = RearAxlePositions.Min(); // 0, or behind the centre of a rear group
            if (DepartureFlat > 1e-9)
            {
                double from = rearmost - DepartureFlat; // where the slope starts, behind the rearmost axle
                if (from > -RearOverhang + 1e-9)
                {
                    points.Add((-RearOverhang, h + (from + RearOverhang) * tanDeparture));
                    points.Add((from, h));
                }
                else
                {
                    points.Add((-RearOverhang, h));
                }
            }
            else
            {
                // The departure line through the rearmost wheel's contact point meets the underside here.
                double meets = tanDeparture > 1e-9 ? rearmost - h / tanDeparture : double.NegativeInfinity;
                if (meets > -RearOverhang + 1e-9)
                {
                    points.Add((-RearOverhang, (rearmost + RearOverhang) * tanDeparture));
                    points.Add((meets, h));
                }
                else
                {
                    points.Add((-RearOverhang, h));
                }
            }

            points.Add((0.0, h));
            points.Add((Wheelbase, h));

            // ------------------------------------------------------------------ the front
            double front = Wheelbase + FrontOverhang;
            double rises = tanApproach > 1e-9 ? Wheelbase + h / tanApproach : double.PositiveInfinity;
            if (rises < front - 1e-9)
            {
                points.Add((rises, h));
                points.Add((front, FrontOverhang * tanApproach));
            }
            else
            {
                points.Add((front, h));
            }

            return points.ToArray();
        }

        /// <summary>Problems with the dimensions, or an empty list.</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            void Positive(double v, string what)
            {
                if (!(v > 0))
                {
                    problems.Add($"{what} must be positive");
                }
            }

            Positive(Length, "length");
            Positive(Width, "width");
            Positive(Wheelbase, "wheelbase");
            Positive(Track, "track");
            Positive(MinTurnRadius, "min_turn_radius");
            if (FrontOverhang < 0 || RearOverhang < 0 || EffectiveFrontOverhang < 0 || EffectiveRearOverhang < 0)
            {
                problems.Add("overhangs can't be negative");
            }

            if (EffectiveFrontOverhang > FrontOverhang + 1e-9 || EffectiveRearOverhang > RearOverhang + 1e-9)
            {
                problems.Add("effective overhangs can't exceed the overall overhangs");
            }

            if (EffectiveWidth > Width + 1e-9 || EffectiveWidth <= 0)
            {
                problems.Add("effective_width must be positive and no more than the width");
            }

            if (Track > Width)
            {
                problems.Add("track can't exceed the width");
            }

            if (MinTurnRadius <= Math.Max(Wheelbase, TurningWheelbase))
            {
                problems.Add("min_turn_radius must be larger than the wheelbase");
            }

            if (TurningWheelbase < 0 || PivotBehind > RearOverhang)
            {
                problems.Add("turning_wheelbase must be 0 (the wheelbase), or between the wheelbase and the wheelbase plus the rear overhang");
            }

            if (RearAxles < 1 || RearAxles > 6 || AxleSpacing < 0 || RearTrack < 0 || RearTrack > Width)
            {
                problems.Add("rear_axles must be 1 to 6, axle_spacing 0 or more, and rear_track no more than the width");
            }

            if (MaxArticulationDeg <= 0 || MaxArticulationDeg > 180)
            {
                problems.Add("max_articulation_deg must be between 0 and 180");
            }

            if (GroundClearance < 0 || ApproachAngleDeg < 0 || ApproachAngleDeg >= 90 || DepartureAngleDeg < 0 || DepartureAngleDeg >= 90)
            {
                problems.Add("ground_clearance must be 0 or more and the approach/departure angles between 0 and 90 degrees");
            }

            if (DepartureFlat < 0)
            {
                problems.Add("departure_flat can't be negative");
            }

            for (int i = 0; i < Trailers.Count; i++)
            {
                TrailerUnit t = Trailers[i];
                string what = Trailers.Count == 1 ? "trailer" : $"trailer {i + 1}";
                if (!(t.Width > 0) || !(t.Wheelbase > 0))
                {
                    problems.Add($"{what}: width and wheelbase (coupling to the centre of its axles) must be positive");
                }
                else if (t.RearOverhang < 0)
                {
                    problems.Add($"{what}: rear_overhang can't be negative");
                }
                else if (t.FrontOverhang < -t.Wheelbase)
                {
                    problems.Add($"{what}: front_overhang can't put the front of the body behind its axles");
                }

                if (t.Track < 0 || t.Track > t.Width)
                {
                    problems.Add($"{what}: track can't be negative or exceed the width");
                }

                if (t.Axles < 1 || t.Axles > 6 || t.AxleSpacing < 0)
                {
                    problems.Add($"{what}: axles must be 1 to 6, and axle_spacing 0 or more");
                }
            }

            return problems;
        }

        /// <summary>
        /// Radius of the turning pivot's path (the rear axle centre, or the point
        /// <see cref="PivotBehind"/> it on a tandem group) in a steady turn whose outer front wheel
        /// is at <paramref name="outerWheelRadius"/>. In a steady turn the instantaneous centre lies
        /// abeam the pivot, so wheel radius² = (pivot radius + track/2)² + turning wheelbase² (with
        /// half the tyre's width added to track/2 when the radius is measured to the tyre's edge).
        /// </summary>
        public double PivotRadius(double outerWheelRadius)
        {
            double tw = Wheelbase + PivotBehind;
            double r = Math.Sqrt(Math.Max(0, outerWheelRadius * outerWheelRadius - tw * tw)) - OuterWheelOffset;
            return Math.Max(0.01, r);
        }

        /// <summary>
        /// Radius of the rear axle centre's path (the centre of the group) in a steady turn whose
        /// outer front wheel is at <paramref name="outerWheelRadius"/>: the pivot's, unless the
        /// vehicle pivots behind the group.
        /// </summary>
        public double RearAxleRadius(double outerWheelRadius) => FromPivot(PivotRadius(outerWheelRadius));

        /// <summary>Outer front wheel radius in a steady turn with the rear axle centre at <paramref name="rearAxleRadius"/>.</summary>
        public double OuterWheelRadius(double rearAxleRadius)
        {
            double a = ToPivot(rearAxleRadius) + OuterWheelOffset, tw = Wheelbase + PivotBehind;
            return Math.Sqrt(a * a + tw * tw);
        }

        /// <summary>The front axle centre's radius in a steady turn with the rear axle centre at <paramref name="rearAxleRadius"/>.</summary>
        public double FrontAxleRadius(double rearAxleRadius)
        {
            double a = ToPivot(rearAxleRadius), tw = Wheelbase + PivotBehind;
            return Math.Sqrt(a * a + tw * tw);
        }

        /// <summary>
        /// The centre of a steady turn of rear axle radius <paramref name="rearAxleRadius"/>, to the
        /// left of <paramref name="pose"/> for <paramref name="side"/> = 1 and to the right for -1.
        /// </summary>
        public Point2 TurnCentre(VehiclePose pose, double rearAxleRadius, double side) =>
            pose.ToWorld(-PivotBehind, side * ToPivot(rearAxleRadius));

        /// <summary>
        /// The angle of the front wheels (a single wheel at the middle of the front axle) that
        /// makes the rear axle centre's path curve at <paramref name="curvature"/>, radians, signed
        /// as the curvature (positive to the left).
        /// </summary>
        public double SteerAngle(double curvature)
        {
            double k = Math.Abs(curvature);
            if (k < 1e-12)
            {
                return 0;
            }

            double pivot = 1 / k, d = PivotBehind;
            double angle = pivot <= d ? Math.PI / 2 : Math.Atan((Wheelbase + d) / Math.Sqrt(pivot * pivot - d * d));
            return Math.Sign(curvature) * angle;
        }

        private double ToPivot(double rearAxleRadius) =>
            Math.Sqrt(Math.Max(0, rearAxleRadius * rearAxleRadius - PivotBehind * PivotBehind));

        private double FromPivot(double pivotRadius) =>
            Math.Sqrt(pivotRadius * pivotRadius + PivotBehind * PivotBehind);

        /// <summary>
        /// Steady-turn radius of a point of the vehicle, given in the vehicle frame, when the outer
        /// front wheel is at <paramref name="outerWheelRadius"/>. <paramref name="left"/> says which
        /// way the vehicle turns (it decides which side is the inside).
        /// </summary>
        public double RadiusOfPoint(double outerWheelRadius, VehiclePoint point, bool left)
        {
            double rp = PivotRadius(outerWheelRadius);
            double lateral = left ? point.Y : -point.Y; // distance towards the centre of the turn
            double d = rp - lateral, along = point.X + PivotBehind;
            return Math.Sqrt(d * d + along * along);
        }

        public VehiclePoint FrontAxleCentre => new VehiclePoint(Wheelbase, 0);

        public VehiclePoint RearAxleCentre => new VehiclePoint(0, 0);

        /// <summary>The front wheel on the outside of a turn: the point of it the turn radius is measured to.</summary>
        public VehiclePoint OuterFrontWheel(bool left) => new VehiclePoint(Wheelbase, left ? -OuterWheelOffset : OuterWheelOffset);

        public VehiclePoint Resolve(ReferencePoint reference, bool leftTurn)
        {
            switch (reference)
            {
                case ReferencePoint.RearAxle:
                    return RearAxleCentre;
                case ReferencePoint.OuterFrontWheel:
                    return OuterFrontWheel(leftTurn);
                default:
                    return FrontAxleCentre;
            }
        }

        /// <summary>
        /// The body outline in the vehicle frame, anticlockwise from the rear-right corner, with
        /// bulges (tan(sweep/4)) for the rounded corners and the curved front and rear ends. Closed.
        /// </summary>
        public (List<VehiclePoint> Points, List<double> Bulges) BodyOutline()
        {
            double hw = Width / 2, he = EffectiveWidth / 2, c = CornerLength;
            double xFront = Wheelbase + EffectiveFrontOverhang, xRear = -EffectiveRearOverhang;
            // Ends: a three-point arc through the two corners and the overall nose/tail: bulge = 2 * sagitta / chord.
            // Corners: tangent to the side, through the effective corner. Anticlockwise round a convex shape,
            // every arc bulges outwards, so every bulge is positive.
            double frontBulge = EffectiveWidth > 1e-9 ? 2 * FrontOverhangRounding / EffectiveWidth : 0;
            double rearBulge = EffectiveWidth > 1e-9 ? 2 * RearOverhangRounding / EffectiveWidth : 0;
            double cornerBulge = Math.Tan(CornerSweep / 4);

            var pts = new List<VehiclePoint>
            {
                new VehiclePoint(xRear, -he),         // rear-right effective corner; corner arc to the side
                new VehiclePoint(xRear + c, -hw),     // right side, full width
                new VehiclePoint(xFront - c, -hw),    // corner arc to the front-right corner
                new VehiclePoint(xFront, -he),        // front-right effective corner; front end arc to the left corner
                new VehiclePoint(xFront, he),         // front-left effective corner; corner arc to the side
                new VehiclePoint(xFront - c, hw),     // left side, full width
                new VehiclePoint(xRear + c, hw),      // corner arc to the rear-left corner
                new VehiclePoint(xRear, he),          // rear-left effective corner; rear end arc closes to the start
            };
            var bulges = new List<double> { cornerBulge, 0, cornerBulge, frontBulge, cornerBulge, 0, cornerBulge, rearBulge };
            return (pts, bulges);
        }

        /// <summary>The four wheels as rectangles in the vehicle frame (front-left, front-right, rear-left, rear-right).</summary>
        public List<List<VehiclePoint>> Wheels(double steer = 0)
        {
            var result = new List<List<VehiclePoint>>();
            (double Left, double Right) front = FrontWheelAngles(steer);
            var centres = new List<(double X, double Y, double Angle)> { (Wheelbase, Track / 2, front.Left), (Wheelbase, -Track / 2, front.Right) };
            foreach (double axle in RearAxlePositions)
            {
                centres.Add((axle, RearTrackWidth / 2, 0));
                centres.Add((axle, -RearTrackWidth / 2, 0));
            }

            foreach (var (x, y, angle) in centres)
            {
                // A tyre's footprint, turned about its own centre by the angle it is steered to.
                double hl = WheelLength / 2, hw = WheelWidth / 2, c = Math.Cos(angle), s = Math.Sin(angle);
                VehiclePoint At(double along, double across) => new VehiclePoint(x + along * c - across * s, y + along * s + across * c);
                result.Add(new List<VehiclePoint> { At(-hl, -hw), At(hl, -hw), At(hl, hw), At(-hl, hw) });
            }

            return result;
        }

        /// <summary>
        /// The angles of the left and right front wheels (radians, positive to the left) when a
        /// single wheel at the middle of the axle is at <paramref name="steer"/>: as Ackermann
        /// steering has them, each square to the line from the turn centre, so the inside wheel
        /// is over further than the outside one.
        /// </summary>
        public (double Left, double Right) FrontWheelAngles(double steer)
        {
            if (Math.Abs(steer) < 1e-9)
            {
                return (0, 0);
            }

            double tw = Wheelbase + PivotBehind;
            double centre = tw / Math.Tan(Math.Min(Math.Abs(steer), 89.9 * Math.PI / 180)); // from the pivot to the turn centre
            double Angle(double across) => Math.Atan2(tw, centre - across);  // across: towards the centre of the turn
            double inside = Angle(Track / 2), outside = Angle(-Track / 2);
            return steer > 0 ? (inside, outside) : (-outside, -inside);
        }

        public DesignVehicle Clone()
        {
            var copy = (DesignVehicle)MemberwiseClone();
            copy.Trailers = Trailers.Select(t => t.Clone()).ToList();
            return copy;
        }
    }

    /// <summary>A point in the vehicle frame: X forward from the rear axle centre, Y to the left.</summary>
    public readonly struct VehiclePoint
    {
        public VehiclePoint(double x, double y)
        {
            X = x;
            Y = y;
        }

        public double X { get; }
        public double Y { get; }

        public override string ToString() => $"({X:0.###}, {Y:0.###})";
    }

    /// <summary>Which point of the vehicle follows the driven path.</summary>
    public enum ReferencePoint
    {
        /// <summary>The centre of the front axle (the steering point); the rear axle tracks in behind it.</summary>
        FrontAxle,

        /// <summary>The centre of the rear axle: the heading is the path tangent, so the path's radii are the rear axle's.</summary>
        RearAxle,

        /// <summary>The front wheel on the outside of the turn: the AS/NZS 2890.1 turn radius is measured here.</summary>
        OuterFrontWheel,
    }

    /// <summary>A vehicle position: rear axle centre and heading (radians, anticlockwise from +X).</summary>
    public readonly struct VehiclePose
    {
        public VehiclePose(Point2 rearAxle, double heading)
        {
            RearAxle = rearAxle;
            Heading = heading;
        }

        public Point2 RearAxle { get; }
        public double Heading { get; }

        public Point2 ToWorld(VehiclePoint p)
        {
            double c = Math.Cos(Heading), s = Math.Sin(Heading);
            return new Point2(RearAxle.X + p.X * c - p.Y * s, RearAxle.Y + p.X * s + p.Y * c);
        }

        public Point2 ToWorld(double x, double y) => ToWorld(new VehiclePoint(x, y));
    }
}
