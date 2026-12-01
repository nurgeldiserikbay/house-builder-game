namespace HouseBuilder.Core.World.Geometry
{
    /// <summary>Stable error codes. Strings match docs fixtures (fixtures/geometry/*.json).</summary>
    public static class GeometryError
    {
        public const string CoordinateOutOfRange = "COORDINATE_OUT_OF_RANGE";
        public const string InvalidSegmentReference = "INVALID_SEGMENT_REFERENCE";
        public const string ZeroLengthSegment = "ZERO_LENGTH_SEGMENT";
        public const string SegmentTooShort = "SEGMENT_TOO_SHORT";
        public const string FractionalIntersection = "FRACTIONAL_INTERSECTION";
        public const string CollinearOverlap = "COLLINEAR_OVERLAP";
        public const string InvalidPolygon = "INVALID_POLYGON";
        public const string InvalidHole = "INVALID_HOLE";
        public const string OffsetNotSupported = "OFFSET_NOT_SUPPORTED";
        public const string OffsetCollapse = "OFFSET_COLLAPSE";
        public const string OpeningOutsideWall = "OPENING_OUTSIDE_WALL";
        public const string OpeningConflict = "OPENING_CONFLICT";
        public const string UnsupportedRoofFootprint = "UNSUPPORTED_ROOF_FOOTPRINT";
        public const string InvalidRoofParameters = "INVALID_ROOF_PARAMETERS";
        public const string NonIntegralDerivedLength = "NON_INTEGRAL_DERIVED_LENGTH";
        public const string SupportCycle = "SUPPORT_CYCLE";
        public const string MissingSupport = "MISSING_SUPPORT";
        public const string NoLatticePointInTolerance = "NO_LATTICE_POINT_IN_TOLERANCE";
    }

    /// <summary>Value-or-error result. Domain operations never throw for invalid player input.</summary>
    public readonly struct GeometryResult<T>
    {
        public readonly T Value;
        public readonly string Error;

        private GeometryResult(T value, string error)
        {
            Value = value;
            Error = error;
        }

        public bool IsOk => Error == null;
        public static GeometryResult<T> Ok(T value) => new GeometryResult<T>(value, null);
        public static GeometryResult<T> Fail(string error) => new GeometryResult<T>(default, error);
        public override string ToString() => IsOk ? "Ok(" + Value + ")" : "Fail(" + Error + ")";
    }
}
