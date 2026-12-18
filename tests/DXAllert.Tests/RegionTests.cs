using DXAllert.Core;
using Xunit;

namespace DXAllert.Tests;

/// <summary>Prefetture giapponesi (WAJA) e province cinesi dal log.</summary>
public class RegionTests
{
    private static WorkedEntry Qso(string call, string state = "", string refs = "") =>
        new(call, "20m", "FT8", "", State: state, AwardRefs: refs);

    [Theory]
    [InlineData("JA7WLY", "3", "03")]    // Iwate (campo STATE senza zero iniziale)
    [InlineData("JI1CNA", "10", "10")]   // Tokyo: numerazione JARL, non ISO (13)
    [InlineData("JA8XYZ", "", "01")]     // distretto 8 = Hokkaido
    [InlineData("JA1XYZ", "", null)]     // distretto 1: più prefetture, non si può sapere
    [InlineData("JA1XYZ", "48", null)]
    public void JapanPrefectureFromStateOrCall(string call, string state, string? expected) =>
        Assert.Equal(expected, JapanPrefectures.Of(Qso(call, state)));

    [Fact]
    public void JapanPrefectureFromLog4OmJcc() =>
        Assert.Equal("08", JapanPrefectures.Of(Qso("JA0JWQ", refs: "JCC\t0801\t\t")));   // Niigata

    [Theory]
    [InlineData("BG7IDX", "GD")]
    [InlineData("BH4BNQ", "SH")]
    [InlineData("BD4UJ", "JS")]
    [InlineData("BY8GA", "CQ")]
    [InlineData("BG0CFD", "XJ")]
    [InlineData("B1Z", "BJ")]
    [InlineData("BA7YA", "HI")]
    public void ChinaProvinceFromCall(string call, string code)
    {
        var p = ChinaProvinces.Of(Qso(call), "China");
        Assert.Equal((code, true), p);
    }

    [Fact]
    public void ChinaProvinceFromStateTaiwanHongKongAndUnknown()
    {
        Assert.Equal(("YN", false), ChinaProvinces.Of(Qso("BG7IDX", "yn"), "China"));
        Assert.Equal(("TW", false), ChinaProvinces.Of(Qso("BV2A"), "Taiwan"));
        Assert.Equal(("HK", false), ChinaProvinces.Of(Qso("VR2XMT"), "Hong Kong"));
        Assert.Null(ChinaProvinces.Of(Qso("BG0ZZZ"), "China"));     // distretto 0, lettera fuori dagli intervalli
        Assert.Null(ChinaProvinces.Of(Qso("JA1AA"), "Japan"));
    }

    [Theory]
    [InlineData("I4ABC", "Italy", "WAIP\tBO\tEMILIA-ROMAGNA\t", "", "BO")]
    [InlineData("IK0ABC", "Italy", "WAIP\tROMA\tLAZIO\t", "", "RM")]     // Log4OM a volte scrive ROMA
    [InlineData("IS0ABC", "Sardinia", "", "ss", "SS")]                   // dal campo STATE
    [InlineData("IK2ABC", "Italy", "", "", null)]                        // il nominativo non dice la provincia
    [InlineData("F5ABC", "France", "WAIP\tBO\t\t", "", null)]
    public void ItalianProvince(string call, string entity, string refs, string state, string? expected) =>
        Assert.Equal(expected, ItalyProvinces.Of(Qso(call, state, refs), entity));

    [Fact]
    public void AdifReadsReferenceFieldsAndPosition()
    {
        const string l4o = """[{"AC":"IOTA","R":"EU-005","G":"EU-005"}]""";
        var e = Assert.Single(AdifParser.Parse(
            "<CALL:5>G4ABC<BAND:3>20m<MODE:3>SSB<IOTA:6>EU-005<SOTA_REF:9>G/LD-001<POTA_REF:21>GB-0001,GB-0002@GB-ENG" +
            "<SIG:3>IIA<SIG_INFO:6>SI-001<LAT:11>N045 30.000<LON:11>W009 15.000" +
            $"<APP_L4ONG_QSO_AWARD_REFERENCES:{l4o.Length}>{l4o}<EOR>"));
        var refs = e.Refs.Select(r => $"{r.Award}:{r.Ref}").ToList();
        Assert.Equal(new[] { "IOTA:EU-005", "SOTA:G/LD-001", "POTA:GB-0001", "POTA:GB-0002", "IIA:SI-001" }, refs);   // IOTA una volta sola
        Assert.Equal(45.5, e.Lat);
        Assert.Equal(-9.25, e.Lon);
    }

    [Fact]
    public void AdifKeepsLog4OmReferences()
    {
        const string refs = """[{"AC":"JCC","R":"2501","SUB":[]},{"AC":"DXCC_QSL","R":"339"}]""";
        var e = Assert.Single(AdifParser.Parse($"<CALL:6>JG3FEA<BAND:3>20m<MODE:2>CW<APP_L4ONG_QSO_AWARD_REFERENCES:{refs.Length}>{refs}<EOR>"));
        Assert.Equal(new[] { new AwardRef("JCC", "2501", "", "") }, e.Refs);
        Assert.Equal("25", JapanPrefectures.Of(e));
    }
}
