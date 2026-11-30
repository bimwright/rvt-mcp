using System;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests.Shared.Infrastructure
{
    public class ParameterUnitConverterTests
    {
        [Theory]
        [InlineData("autodesk.spec.aec:length-2.0.1", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec:distance-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec:sheetLength-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.piping:pipeSize-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.piping:pipeSize-2.0.1", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.hvac:ductSize-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.piping:pipeInsulationThickness-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.hvac:ductInsulationThickness-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.hvac:ductLiningThickness-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.electrical:cableTraySize-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.electrical:conduitSize-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.structural:barDiameter-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.electrical:wireDiameter-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.structural:sectionDimension-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.structural:displacement-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec.piping:roughness-2.0.0", ParameterUnitConverter.SpecLength)]
        [InlineData("autodesk.spec.aec:area-2.0.0", ParameterUnitConverter.SpecArea)]
        [InlineData("autodesk.spec.aec.structural:sectionArea-2.0.0", ParameterUnitConverter.SpecArea)]
        [InlineData("autodesk.spec.aec:volume-2.0.0", ParameterUnitConverter.SpecVolume)]
        [InlineData("autodesk.spec.aec:angle-2.0.0", ParameterUnitConverter.SpecAngle)]
        [InlineData("autodesk.spec.aec:number-2.0.0", ParameterUnitConverter.SpecDimensionless)]
        [InlineData("autodesk.spec.aec:currency-2.0.0", ParameterUnitConverter.SpecDimensionless)]
        [InlineData("", ParameterUnitConverter.SpecDimensionless)]
        [InlineData(null, ParameterUnitConverter.SpecDimensionless)]
        [InlineData("autodesk.spec.aec.piping:slope-2.0.0", ParameterUnitConverter.SpecUnmappedPhysical)]
        [InlineData("autodesk.spec.aec.piping:flow-2.0.0", ParameterUnitConverter.SpecUnmappedPhysical)]
        [InlineData("autodesk.spec.aec.piping:pressure-2.0.0", ParameterUnitConverter.SpecUnmappedPhysical)]
        [InlineData("autodesk.spec.aec.hvac:velocity-2.0.0", ParameterUnitConverter.SpecUnmappedPhysical)]
        public void ClassifySpecTypeId_maps_revit_specs_to_six_canonical_kinds(string typeId, string expectedKind)
        {
            Assert.Equal(expectedKind, ParameterUnitConverter.ClassifySpecTypeId(typeId));
        }

        [Fact]
        public void PipeSize_plain_double_converts_from_millimeters_to_feet_regression_issue_80()
        {
            var specId = "autodesk.spec.aec.piping:pipeSize-2.0.1";
            var kind = ParameterUnitConverter.ClassifySpecTypeId(specId);
            Assert.Equal(ParameterUnitConverter.SpecLength, kind);

            Assert.True(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                "32", kind, specId, out var parsed, out var internalFt, out var unit, out var err));
            Assert.Null(err);
            Assert.Equal(32.0, parsed);
            Assert.Equal("millimeters", unit);
            Assert.Equal(32.0 / 304.8, internalFt, precision: 8);
        }

        [Theory]
        [InlineData("32 mm", ParameterUnitConverter.SpecLength, 32.0 / 304.8, "millimeters")]
        [InlineData("3.2 cm", ParameterUnitConverter.SpecLength, 3.2 / 30.48, "centimeters")]
        [InlineData("1.5 m", ParameterUnitConverter.SpecLength, 1.5 / 0.3048, "meters")]
        [InlineData("4 in", ParameterUnitConverter.SpecLength, 4.0 / 12.0, "inches")]
        [InlineData("4\"", ParameterUnitConverter.SpecLength, 4.0 / 12.0, "inches")]
        [InlineData("1.5 ft", ParameterUnitConverter.SpecLength, 1.5, "feet")]
        [InlineData("1.5'", ParameterUnitConverter.SpecLength, 1.5, "feet")]
        [InlineData("100 cm2", ParameterUnitConverter.SpecArea, 100.0 / (30.48 * 30.48), "squareCentimeters")]
        [InlineData("144 in2", ParameterUnitConverter.SpecArea, 1.0, "squareInches")]
        [InlineData("10 sf", ParameterUnitConverter.SpecArea, 10.0, "squareFeet")]
        [InlineData("10 ft2", ParameterUnitConverter.SpecArea, 10.0, "squareFeet")]
        [InlineData("1728 in3", ParameterUnitConverter.SpecVolume, 1.0, "cubicInches")]
        [InlineData("2 cf", ParameterUnitConverter.SpecVolume, 2.0, "cubicFeet")]
        [InlineData("90 deg", ParameterUnitConverter.SpecAngle, Math.PI / 2.0, "degrees")]
        [InlineData("90°", ParameterUnitConverter.SpecAngle, Math.PI / 2.0, "degrees")]
        [InlineData("1.5707963267948966 rad", ParameterUnitConverter.SpecAngle, Math.PI / 2.0, "radians")]
        public void Element_parameter_double_accepts_metric_and_imperial_inline_units(
            string rawValue,
            string specKind,
            double expectedInternal,
            string expectedUnitName)
        {
            Assert.True(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                rawValue, specKind, out _, out var actualInternal, out var actualUnit, out var err));
            Assert.Null(err);
            Assert.Equal(expectedUnitName, actualUnit);
            Assert.Equal(expectedInternal, actualInternal, precision: 6);
        }

        [Theory]
        [InlineData("3' - 6\"")]
        [InlineData("3'6\"")]
        [InlineData("1 1/2\"")]
        public void Compound_or_fractional_imperial_is_rejected_with_display_hint(string rawValue)
        {
            Assert.False(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                rawValue, ParameterUnitConverter.SpecLength, out _, out _, out _, out var err));
            Assert.NotNull(err);
            Assert.Contains("valueType='display'", err, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("32,5")]
        [InlineData("32,5 mm")]
        public void Decimal_comma_is_rejected_with_clear_dot_or_display_hint(string rawValue)
        {
            Assert.False(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                rawValue, ParameterUnitConverter.SpecLength, out _, out _, out _, out var err));
            Assert.NotNull(err);
            Assert.Contains("Decimal comma", err, StringComparison.Ordinal);
            Assert.Contains("'.'", err, StringComparison.Ordinal);
            Assert.Contains("valueType='display'", err, StringComparison.Ordinal);

            Assert.False(ParameterUnitConverter.TryParseInternalDouble(rawValue, out _, out var internalErr));
            Assert.Contains("Decimal comma", internalErr, StringComparison.Ordinal);
        }

        [Fact]
        public void ByGuid_valueType_display_and_internal_reject_conflicting_explicit_unit()
        {
            Assert.True(ParameterUnitConverter.TryValidateByGuidValueTypeAndUnit("display", "auto", out var ok1));
            Assert.Null(ok1);
            Assert.True(ParameterUnitConverter.TryValidateByGuidValueTypeAndUnit("display", null, out var ok2));
            Assert.Null(ok2);

            Assert.False(ParameterUnitConverter.TryValidateByGuidValueTypeAndUnit("display", "mm", out var dispConflict));
            Assert.Contains("Conflicting", dispConflict, StringComparison.OrdinalIgnoreCase);

            Assert.False(ParameterUnitConverter.TryValidateByGuidValueTypeAndUnit("display", "internal", out var dispInternalConflict));
            Assert.Contains("Conflicting", dispInternalConflict, StringComparison.OrdinalIgnoreCase);

            Assert.True(ParameterUnitConverter.TryValidateByGuidValueTypeAndUnit("internal", "auto", out var ok3));
            Assert.Null(ok3);
            Assert.True(ParameterUnitConverter.TryValidateByGuidValueTypeAndUnit("internal", "internal", out var ok4));
            Assert.Null(ok4);

            Assert.False(ParameterUnitConverter.TryValidateByGuidValueTypeAndUnit("internal", "mm", out var intConflict));
            Assert.Contains("Conflicting", intConflict, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Unmapped_physical_spec_rejects_plain_double_but_allows_explicit_internal_and_dimensionless_passes()
        {
            var slopeSpec = "autodesk.spec.aec.piping:slope-2.0.0";
            var slopeKind = ParameterUnitConverter.ClassifySpecTypeId(slopeSpec);
            Assert.Equal(ParameterUnitConverter.SpecUnmappedPhysical, slopeKind);

            Assert.False(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                "2", slopeKind, slopeSpec, out _, out _, out _, out var plainErr));
            Assert.NotNull(plainErr);
            Assert.Contains(slopeSpec, plainErr, StringComparison.Ordinal);
            Assert.Contains("valueType='display'", plainErr, StringComparison.Ordinal);
            Assert.Contains("valueType='internal'", plainErr, StringComparison.Ordinal);

            Assert.True(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                "0.02 internal", slopeKind, slopeSpec, out var parsed, out var internalVal, out var unit, out var err));
            Assert.Null(err);
            Assert.Equal(0.02, parsed);
            Assert.Equal(0.02, internalVal);
            Assert.Equal("internal", unit);

            // Dimensionless Number parameter keeps accepting plain doubles.
            var numKind = ParameterUnitConverter.ClassifySpecTypeId("autodesk.spec.aec:number-2.0.0");
            Assert.Equal(ParameterUnitConverter.SpecDimensionless, numKind);
            Assert.True(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                "4", numKind, "autodesk.spec.aec:number-2.0.0", out var numParsed, out var numInternal, out var numUnit, out var numErr));
            Assert.Null(numErr);
            Assert.Equal(4.0, numParsed);
            Assert.Equal(4.0, numInternal);
            Assert.Equal("internal", numUnit);

            // Dimensionless rejects physical unit suffix.
            Assert.False(ParameterUnitConverter.TryParseAndConvertElementParameterDouble(
                "4 mm", numKind, out _, out _, out _, out var mismatchErr));
            Assert.Contains("incompatible", mismatchErr, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void TryParseInternalDouble_accepts_plain_or_internal_and_rejects_unit_suffixes_and_non_finite()
        {
            Assert.True(ParameterUnitConverter.TryParseInternalDouble("0.333333", out var plain, out var plainErr));
            Assert.Null(plainErr);
            Assert.Equal(0.333333, plain, precision: 6);

            Assert.True(ParameterUnitConverter.TryParseInternalDouble("0.5 internal", out var explicitInternal, out var expErr));
            Assert.Null(expErr);
            Assert.Equal(0.5, explicitInternal, precision: 6);

            Assert.False(ParameterUnitConverter.TryParseInternalDouble("32 mm", out _, out var suffixErr));
            Assert.Contains("valueType 'internal'", suffixErr, StringComparison.Ordinal);

            Assert.False(ParameterUnitConverter.TryParseInternalDouble("4 in", out _, out _));
            Assert.False(ParameterUnitConverter.TryParseInternalDouble("NaN", out _, out _));
            Assert.False(ParameterUnitConverter.TryParseInternalDouble("Infinity", out _, out _));
        }

        [Fact]
        public void ByGuid_writer_supports_imperial_units_and_rejects_conflicts()
        {
            Assert.True(ParameterUnitConverter.TryParseAndConvertByGuidDouble(
                "4 in", ParameterUnitConverter.SpecLength, "auto", out var ft1, out var unit1, out var err1));
            Assert.Null(err1);
            Assert.Equal("in", unit1);
            Assert.Equal(4.0 / 12.0, ft1, precision: 8);

            Assert.True(ParameterUnitConverter.TryParseAndConvertByGuidDouble(
                "4", ParameterUnitConverter.SpecLength, "in", out var ft2, out var unit2, out var err2));
            Assert.Null(err2);
            Assert.Equal("in", unit2);
            Assert.Equal(4.0 / 12.0, ft2, precision: 8);

            Assert.False(ParameterUnitConverter.TryParseAndConvertByGuidDouble(
                "4 in", ParameterUnitConverter.SpecLength, "mm", out _, out _, out var conflictErr));
            Assert.Contains("Conflicting", conflictErr, StringComparison.OrdinalIgnoreCase);

            Assert.True(ParameterUnitConverter.TryParseAndConvertByGuidDouble(
                "4", ParameterUnitConverter.SpecDimensionless, "auto", out var rawNum, out var numUnit, out var numErr));
            Assert.Null(numErr);
            Assert.Equal("internal", numUnit);
            Assert.Equal(4.0, rawNum);
        }

        [Fact]
        public void TryConvertFromInternalToCanonical_round_trips_pipe_size_and_other_canonical_specs()
        {
            Assert.True(ParameterUnitConverter.TryConvertFromInternalToCanonical(
                32.0 / 304.8, ParameterUnitConverter.SpecLength, out var mm32, out var u1));
            Assert.Equal(32.0, mm32, precision: 6);
            Assert.Equal("mm", u1);

            Assert.True(ParameterUnitConverter.TryConvertFromInternalToCanonical(
                4.0 / 12.0, ParameterUnitConverter.SpecLength, out var mm4In, out var u2));
            Assert.Equal(101.6, mm4In, precision: 6);
            Assert.Equal("mm", u2);

            Assert.True(ParameterUnitConverter.TryConvertFromInternalToCanonical(
                10.763910416709722, ParameterUnitConverter.SpecArea, out var m2, out var u3));
            Assert.Equal(1.0, m2, precision: 5);
            Assert.Equal("m2", u3);

            Assert.True(ParameterUnitConverter.TryConvertFromInternalToCanonical(
                35.31466672148859, ParameterUnitConverter.SpecVolume, out var m3, out var u4));
            Assert.Equal(1.0, m3, precision: 5);
            Assert.Equal("m3", u4);

            Assert.True(ParameterUnitConverter.TryConvertFromInternalToCanonical(
                Math.PI / 2.0, ParameterUnitConverter.SpecAngle, out var deg, out var u5));
            Assert.Equal(90.0, deg, precision: 6);
            Assert.Equal("deg", u5);

            Assert.False(ParameterUnitConverter.TryConvertFromInternalToCanonical(
                4.0, ParameterUnitConverter.SpecDimensionless, out _, out _));
            Assert.False(ParameterUnitConverter.TryConvertFromInternalToCanonical(
                0.02, ParameterUnitConverter.SpecUnmappedPhysical, out _, out _));
            Assert.False(ParameterUnitConverter.TryConvertFromInternalToCanonical(
                double.NaN, ParameterUnitConverter.SpecLength, out _, out _));
        }

        [Theory]
        [InlineData("autodesk.unit.unit:millimeters-1.0.1", "mm")]
        [InlineData("autodesk.unit.unit:meters-1.0.1", "m")]
        [InlineData("autodesk.unit.unit:feetFractionalInches-1.0.1", "ft-in")]
        [InlineData("autodesk.unit.unit:fractionalInches-1.0.1", "in")]
        [InlineData("autodesk.unit.unit:squareMeters-1.0.1", "m2")]
        [InlineData("autodesk.unit.unit:squareFeet-1.0.1", "ft2")]
        [InlineData("autodesk.unit.unit:cubicMeters-1.0.1", "m3")]
        [InlineData("autodesk.unit.unit:cubicFeet-1.0.1", "ft3")]
        [InlineData("autodesk.unit.unit:degrees-1.0.1", "deg")]
        [InlineData("autodesk.unit.unit:percentage-1.0.1", "%")]
        [InlineData("autodesk.unit.unit:riseDividedBy12Inches-1.0.1", "in/12in")]
        [InlineData("autodesk.unit.unit:customUnit-1.0.0", "customUnit")]
        [InlineData(null, null)]
        [InlineData("", null)]
        public void MapUnitTypeIdToLabel_returns_concise_labels(string unitTypeId, string expected)
        {
            Assert.Equal(expected, ParameterUnitConverter.MapUnitTypeIdToLabel(unitTypeId));
        }
    }
}
