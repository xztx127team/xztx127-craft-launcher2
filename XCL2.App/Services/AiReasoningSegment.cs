namespace XCL2.App.Services;

/// <summary>One contiguous phase of public provider reasoning; offsets use visible UTF-16 text.</summary>
internal sealed record AiReasoningSegment(int Index, int TextOffset, string Reasoning, string Summary, bool Completed);
