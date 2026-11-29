using System.Text;

namespace XCL2.App.Services;

/// <summary>Some compatible endpoints return public reasoning inside think tags instead of a
/// separate field. Split incrementally, including fragmented tags; keep Markdown code examples literal.</summary>
internal sealed class AiPublicContentSplitter
{
    internal sealed record Part(bool Reasoning, string Text, bool Completed = false);
    private string _pending = "";
    private bool _reasoning;
    private int _codeTicks, _tickRun;
    internal IReadOnlyList<Part> Feed(string chunk, bool final = false)
    {
        var parts = new List<Part>();
        var buffer = new StringBuilder();
        bool kind = _reasoning;
        void Flush()
        {
            if (buffer.Length == 0) return;
            parts.Add(new(kind,buffer.ToString()));buffer.Clear();
        }
        void Append(char c)
        {
            if(kind!=_reasoning){Flush();kind=_reasoning;}
            buffer.Append(c);
            if(_reasoning)return;
            if(c=='`'){_tickRun++;return;}
            if(_tickRun>0)
            {
                if(_codeTicks==0)_codeTicks=_tickRun;
                else if(_tickRun>=_codeTicks)_codeTicks=0;
                _tickRun=0;
            }
        }
        void Ordinary(char c)
        {
            // Resolve a closing code delimiter before deciding whether '<' opens a tag.
            if(c!='`'&&_tickRun>0)
            {
                if(_codeTicks==0)_codeTicks=_tickRun;
                else if(_tickRun>=_codeTicks)_codeTicks=0;
                _tickRun=0;
            }
            if(c=='<'&&(_reasoning||_codeTicks==0))_pending="<";
            else Append(c);
        }
        foreach(var c in chunk)
        {
            if(_pending.Length==0){Ordinary(c);continue;}
            _pending+=c;
            var tags=_reasoning?new[]{"</think>","</thinking>"}:new[]{"<think>","<thinking>"};
            if(tags.Contains(_pending,StringComparer.OrdinalIgnoreCase))
            {
                Flush();
                if (_reasoning) parts.Add(new(true, "", Completed: true));
                _reasoning=!_reasoning;kind=_reasoning;_pending="";
            }
            else if(!tags.Any(t=>t.StartsWith(_pending,StringComparison.OrdinalIgnoreCase)))
            {
                var literal=_pending;_pending="";
                for(int i=0;i<literal.Length-1;i++)Append(literal[i]);
                Ordinary(literal[^1]);
            }
        }
        if(final&&_pending.Length>0){foreach(var c in _pending)Append(c);_pending="";}
        Flush();return parts;
    }
}
