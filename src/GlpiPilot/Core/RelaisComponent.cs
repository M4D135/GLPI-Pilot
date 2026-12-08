namespace GlpiPilot.Core;

/// <summary>What a component actually did during one question. Readiness and installation are separate settings.</summary>
public sealed record RelaisComponent(string State, string Detail, int? Calls = null, int? Ready = null, int? Total = null,
    int? Texts = null, int? Tickets = null, int? Sheets = null, int? Memory = null, int? Documents = null);
