using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Common;

namespace FactionFramework
{
    // ChatCommand's Word parser does not group quotes. Keep lexical rules shared
    // by declared arguments, variable command options and copyable reply commands.
    public static class FactionCommandArguments
    {
        public static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        public static bool TryParse(string? input, out string[] values, out string error)
        {
            input ??= "";
            var result = new List<string>();
            int pos = 0;
            error = "";
            values = Array.Empty<string>();
            while (pos < input.Length)
            {
                while (pos < input.Length && char.IsWhiteSpace(input[pos])) pos++;
                if (pos == input.Length) break;
                bool quoted = input[pos] == '"';
                if (quoted) pos++;
                bool closed = !quoted;
                var value = new StringBuilder();
                while (pos < input.Length)
                {
                    char c = input[pos++];
                    if (quoted && c == '"') { closed = true; break; }
                    if (!quoted && char.IsWhiteSpace(c)) break;
                    if (!quoted && c == '"')
                    { error = "Start a quoted argument with a double quote, and separate arguments with spaces."; return false; }
                    if (c == '|')
                    {
                        if (!quoted) { error = "Pipe separators are no longer supported. Separate arguments with spaces; enclose values containing spaces in double quotes."; return false; }
                    }
                    if (quoted && c == '\\' && pos < input.Length && input[pos] is '"' or '\\') c = input[pos++];
                    value.Append(c);
                }
                if (!closed) { error = "Unclosed double quote. Close the quoted argument before running the command."; return false; }
                if (quoted && pos < input.Length && !char.IsWhiteSpace(input[pos]))
                { error = "Separate arguments with whitespace after the closing double quote."; return false; }
                result.Add(value.ToString());
            }
            values = result.ToArray();
            return true;
        }
    }

    internal sealed class FactionQuotedArgumentParser : ArgumentParserBase
    {
        private readonly bool last;
        private string? value;
        public FactionQuotedArgumentParser(string name, bool mandatory = true, bool last = true) : base(name, mandatory)
        {
            this.last = last;
            argCount = -1; // One logical value may span multiple engine CmdArgs words.
        }
        public override void PreProcess(TextCommandCallingArgs args) { base.PreProcess(args); value = null; }
        public override object GetValue() => value!;
        public override void SetValue(object data) => value = (string)data;
        public override string GetSyntaxExplanation(string indent) => indent + GetSyntax() + " — enclose values containing spaces in double quotes; escape embedded quotes as \\\".";
        public override EnumParseResult TryProcess(TextCommandCallingArgs args, Action<AsyncParseResults>? onReady = null)
        {
            if (!FactionCommandArguments.TryParse(args.RawArgs.PopAll(), out var parts, out var error))
            { lastErrorMessage = error; return EnumParseResult.Bad; }
            if (parts.Length == 0)
            {
                if (isMandatoryArg) { lastErrorMessage = "Argument is missing."; return EnumParseResult.Bad; }
                return EnumParseResult.Good;
            }
            if (last && parts.Length > 1)
            { lastErrorMessage = "Too many arguments. Enclose names or values containing spaces in double quotes."; return EnumParseResult.Bad; }
            value = parts[0];
            // Append logical values without sending their contents through the
            // engine's whitespace tokenizer a second time.
            foreach (string part in parts.Skip(1)) args.RawArgs.AppendSingle(FactionCommandArguments.Quote(part));
            return EnumParseResult.Good;
        }
    }

    internal sealed class FactionQuotedOptionsParser : ArgumentParserBase
    {
        private string[] values = Array.Empty<string>();
        public FactionQuotedOptionsParser(string name) : base(name, false) { argCount = -1; }
        public override void PreProcess(TextCommandCallingArgs args) { base.PreProcess(args); values = Array.Empty<string>(); }
        public override object GetValue() => values;
        public override void SetValue(object data) => values = (string[])data;
        public override string GetSyntaxExplanation(string indent) => indent + GetSyntax() + " — space-separated arguments; use double quotes around each value containing spaces.";
        public override EnumParseResult TryProcess(TextCommandCallingArgs args, Action<AsyncParseResults>? onReady = null)
        {
            if (FactionCommandArguments.TryParse(args.RawArgs.PopAll(), out values, out var error)) return EnumParseResult.Good;
            lastErrorMessage = error;
            return EnumParseResult.Bad;
        }
    }
}
