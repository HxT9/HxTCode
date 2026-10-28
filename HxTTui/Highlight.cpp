#include "Highlight.h"

#include <algorithm>
#include <string>

namespace {
    using Words = std::vector<std::u32string_view>;

    const Words cppWords = {
        U"alignas", U"alignof", U"auto", U"bool", U"break", U"case", U"catch", U"char", U"char8_t", U"char16_t",
        U"char32_t", U"class", U"const", U"consteval", U"constexpr", U"constinit", U"const_cast", U"continue",
        U"co_await", U"co_return", U"co_yield", U"decltype", U"default", U"delete", U"do", U"double",
        U"dynamic_cast", U"else", U"enum", U"explicit", U"export", U"extern", U"false", U"final", U"float", U"for",
        U"friend", U"goto", U"if", U"inline", U"int", U"long", U"mutable", U"namespace", U"new", U"noexcept",
        U"nullptr", U"operator", U"override", U"private", U"protected", U"public", U"register",
        U"reinterpret_cast", U"return", U"short", U"signed", U"sizeof", U"static", U"static_assert",
        U"static_cast", U"struct", U"switch", U"template", U"this", U"thread_local", U"throw", U"true", U"try",
        U"typedef", U"typeid", U"typename", U"union", U"unsigned", U"using", U"virtual", U"void", U"volatile",
        U"wchar_t", U"while", U"size_t", U"int8_t", U"int16_t", U"int32_t", U"int64_t", U"uint8_t", U"uint16_t",
        U"uint32_t", U"uint64_t"
    };

    const Words csWords = {
        U"abstract", U"as", U"async", U"await", U"base", U"bool", U"break", U"byte", U"case", U"catch", U"char",
        U"checked", U"class", U"const", U"continue", U"decimal", U"default", U"delegate", U"do", U"double",
        U"else", U"enum", U"event", U"explicit", U"extern", U"false", U"finally", U"fixed", U"float", U"for",
        U"foreach", U"get", U"goto", U"if", U"implicit", U"in", U"init", U"int", U"interface", U"internal", U"is",
        U"lock", U"long", U"namespace", U"new", U"null", U"object", U"operator", U"out", U"override", U"params",
        U"private", U"protected", U"public", U"readonly", U"record", U"ref", U"return", U"sbyte", U"sealed",
        U"set", U"short", U"sizeof", U"stackalloc", U"static", U"string", U"struct", U"switch", U"this",
        U"throw", U"true", U"try", U"typeof", U"uint", U"ulong", U"unchecked", U"unsafe", U"ushort", U"using",
        U"var", U"virtual", U"void", U"volatile", U"when", U"where", U"while", U"yield"
    };

    const Words jsWords = {
        U"any", U"as", U"async", U"await", U"boolean", U"break", U"case", U"catch", U"class", U"const",
        U"continue", U"debugger", U"default", U"delete", U"do", U"else", U"enum", U"export", U"extends",
        U"false", U"finally", U"for", U"from", U"function", U"get", U"if", U"implements", U"import", U"in",
        U"instanceof", U"interface", U"let", U"never", U"new", U"null", U"number", U"of", U"private",
        U"protected", U"public", U"readonly", U"return", U"set", U"static", U"string", U"super", U"switch",
        U"this", U"throw", U"true", U"try", U"type", U"typeof", U"undefined", U"unknown", U"var", U"void",
        U"while", U"with", U"yield"
    };

    const Words javaWords = {
        U"abstract", U"assert", U"boolean", U"break", U"byte", U"case", U"catch", U"char", U"class", U"const",
        U"continue", U"default", U"do", U"double", U"else", U"enum", U"extends", U"false", U"final", U"finally",
        U"float", U"for", U"if", U"implements", U"import", U"instanceof", U"int", U"interface", U"long",
        U"native", U"new", U"null", U"package", U"private", U"protected", U"public", U"record", U"return",
        U"short", U"static", U"super", U"switch", U"synchronized", U"this", U"throw", U"throws", U"transient",
        U"true", U"try", U"var", U"void", U"volatile", U"while"
    };

    const Words rustWords = {
        U"as", U"async", U"await", U"bool", U"break", U"char", U"const", U"continue", U"crate", U"dyn", U"else",
        U"enum", U"Err", U"extern", U"f32", U"f64", U"false", U"fn", U"for", U"i8", U"i16", U"i32", U"i64",
        U"i128", U"if", U"impl", U"in", U"isize", U"let", U"loop", U"match", U"mod", U"move", U"mut", U"None",
        U"Ok", U"Option", U"pub", U"ref", U"Result", U"return", U"self", U"Self", U"Some", U"static", U"str",
        U"String", U"struct", U"super", U"trait", U"true", U"type", U"u8", U"u16", U"u32", U"u64", U"u128",
        U"unsafe", U"use", U"usize", U"Vec", U"where", U"while"
    };

    const Words goWords = {
        U"bool", U"break", U"byte", U"case", U"chan", U"const", U"continue", U"default", U"defer", U"else",
        U"error", U"fallthrough", U"false", U"float32", U"float64", U"for", U"func", U"go", U"goto", U"if",
        U"import", U"int", U"int8", U"int16", U"int32", U"int64", U"interface", U"map", U"nil", U"package",
        U"range", U"return", U"rune", U"select", U"string", U"struct", U"switch", U"true", U"type", U"uint",
        U"uint8", U"uint16", U"uint32", U"uint64", U"var"
    };

    const Words pythonWords = {
        U"False", U"None", U"True", U"and", U"as", U"assert", U"async", U"await", U"break", U"case", U"class",
        U"continue", U"def", U"del", U"elif", U"else", U"except", U"finally", U"for", U"from", U"global", U"if",
        U"import", U"in", U"is", U"lambda", U"match", U"nonlocal", U"not", U"or", U"pass", U"raise", U"return",
        U"self", U"try", U"while", U"with", U"yield"
    };

    const Words shellWords = {
        U"alias", U"break", U"case", U"cd", U"continue", U"declare", U"do", U"done", U"echo", U"elif", U"else",
        U"esac", U"exit", U"export", U"fi", U"for", U"function", U"if", U"in", U"local", U"readonly", U"return",
        U"set", U"shift", U"source", U"then", U"unset", U"until", U"while"
    };

    // Matched without case.
    const Words powershellWords = {
        U"begin", U"break", U"catch", U"class", U"continue", U"do", U"else", U"elseif", U"end", U"exit",
        U"filter", U"finally", U"for", U"foreach", U"function", U"if", U"in", U"param", U"process", U"return",
        U"switch", U"throw", U"trap", U"try", U"until", U"while"
    };

    // Matched without case.
    const Words sqlWords = {
        U"all", U"alter", U"and", U"as", U"asc", U"begin", U"between", U"by", U"case", U"commit", U"count",
        U"create", U"delete", U"desc", U"distinct", U"drop", U"else", U"end", U"exists", U"foreign", U"from",
        U"group", U"having", U"in", U"index", U"inner", U"insert", U"into", U"is", U"join", U"key", U"left",
        U"like", U"limit", U"not", U"null", U"on", U"or", U"order", U"outer", U"primary", U"references",
        U"right", U"select", U"set", U"table", U"then", U"union", U"update", U"values", U"view", U"when",
        U"where"
    };

    const Words jsonWords = { U"true", U"false", U"null" };

    struct Spec {
        const Words* words;
        std::u32string_view lineComment;
        std::u32string_view blockOpen;
        std::u32string_view blockClose;
        std::u32string_view quotes;
        bool tripleQuotes = false;     // Python """ and '''
        bool dollarVariables = false;  // $name, ${name}
        bool directives = false;       // C preprocessor lines
        bool keys = false;             // JSON: a string before ':' is a key
        bool noCase = false;
        bool calls = true;             // a name before '(' is a function
        bool commentAfterSpace = false; // shells: '#' only starts a comment at a word's start
    };

    const Spec cpp{ &cppWords, U"//", U"/*", U"*/", U"\"'", false, false, true };
    const Spec cs{ &csWords, U"//", U"/*", U"*/", U"\"'", false, false, true };
    const Spec js{ &jsWords, U"//", U"/*", U"*/", U"\"'`" };
    const Spec java{ &javaWords, U"//", U"/*", U"*/", U"\"'" };
    const Spec rust{ &rustWords, U"//", U"/*", U"*/", U"\"" };
    const Spec go{ &goWords, U"//", U"/*", U"*/", U"\"'`" };
    const Spec python{ &pythonWords, U"#", U"", U"", U"\"'", true };
    const Spec shell{ &shellWords, U"#", U"", U"", U"\"'", false, true, false, false, false, false, true };
    const Spec powershell{ &powershellWords, U"#", U"<#", U"#>", U"\"'", false, true, false, false, true };
    const Spec sql{ &sqlWords, U"--", U"/*", U"*/", U"'\"", false, false, false, false, true };
    const Spec json{ &jsonWords, U"", U"", U"", U"\"", false, false, false, true, false, false };

    char32_t lower(char32_t ch)
    {
        return ch >= U'A' && ch <= U'Z' ? ch + (U'a' - U'A') : ch;
    }

    std::u32string lowered(std::u32string_view s)
    {
        std::u32string out(s);
        for (char32_t& ch : out)
            ch = lower(ch);
        return out;
    }

    // Diff gets its own line-based coloring; this one only marks it.
    const Spec diff{ &jsonWords };
    const Spec* const DiffSpec = &diff;

    const Spec* specFor(std::u32string_view language)
    {
        std::u32string name = lowered(language);
        auto is = [&](std::initializer_list<std::u32string_view> names) {
            return std::find(names.begin(), names.end(), name) != names.end();
        };

        if (is({ U"cpp", U"c++", U"c", U"cc", U"cxx", U"h", U"hpp", U"hxx" }))
            return &cpp;
        if (is({ U"cs", U"csharp", U"c#" }))
            return &cs;
        if (is({ U"js", U"javascript", U"jsx", U"ts", U"typescript", U"tsx", U"mjs" }))
            return &js;
        if (is({ U"java", U"kotlin", U"kt" }))
            return &java;
        if (is({ U"rust", U"rs" }))
            return &rust;
        if (is({ U"go", U"golang" }))
            return &go;
        if (is({ U"python", U"py", U"python3" }))
            return &python;
        if (is({ U"bash", U"sh", U"shell", U"zsh", U"console", U"shellsession" }))
            return &shell;
        if (is({ U"powershell", U"ps1", U"pwsh", U"ps" }))
            return &powershell;
        if (is({ U"sql" }))
            return &sql;
        if (is({ U"json", U"jsonc" }))
            return &json;
        if (is({ U"diff", U"patch" }))
            return DiffSpec;
        return nullptr;
    }

    bool identStart(char32_t ch)
    {
        return (ch >= U'a' && ch <= U'z') || (ch >= U'A' && ch <= U'Z') || ch == U'_';
    }

    bool digit(char32_t ch)
    {
        return ch >= U'0' && ch <= U'9';
    }

    bool identChar(char32_t ch)
    {
        return identStart(ch) || digit(ch);
    }

    enum Open { None = 0, BlockComment, TripleDouble, TripleSingle };

    struct Line {
        std::u32string_view text;
        std::vector<Color>& out;

        void paint(size_t from, size_t to, Color color)
        {
            to = std::min(to, text.size());
            for (size_t i = from; i < to; ++i)
                out[i] = color;
        }

        bool at(size_t i, std::u32string_view s) const
        {
            return !s.empty() && text.substr(i, s.size()) == s;
        }

        // End of the quoted string starting at `i`, past the closing quote (or the line's end).
        size_t stringEnd(size_t i) const
        {
            char32_t quote = text[i];
            size_t j = i + 1;
            while (j < text.size() && text[j] != quote)
                j += text[j] == U'\\' ? 2 : 1;
            return std::min(j + 1, text.size());
        }

        size_t skipSpaces(size_t i) const
        {
            while (i < text.size() && (text[i] == U' ' || text[i] == U'\t'))
                ++i;
            return i;
        }
    };

    bool isWord(const Spec& spec, std::u32string_view word)
    {
        if (!spec.noCase)
            return std::find(spec.words->begin(), spec.words->end(), word) != spec.words->end();
        std::u32string low = lowered(word);
        return std::find(spec.words->begin(), spec.words->end(), low) != spec.words->end();
    }

    void diffLine(Line& line)
    {
        if (line.text.empty())
            return;
        Color color = Theme::CodeText;
        if (line.at(0, U"@@"))
            color = Theme::DiffHunk;
        else if (line.text[0] == U'+')
            color = Theme::DiffAdded;
        else if (line.text[0] == U'-')
            color = Theme::DiffRemoved;
        line.paint(0, line.text.size(), color);
    }

    void codeLine(const Spec& spec, Line& line, HighlightState& state)
    {
        std::u32string_view text = line.text;
        size_t n = text.size();
        size_t i = 0;

        // Whatever the last line left open.
        if (state.open == BlockComment) {
            size_t close = text.find(spec.blockClose);
            if (close == std::u32string_view::npos) {
                line.paint(0, n, Theme::Comment);
                return;
            }
            i = close + spec.blockClose.size();
            line.paint(0, i, Theme::Comment);
            state.open = None;
        }
        else if (state.open == TripleDouble || state.open == TripleSingle) {
            size_t close = text.find(state.open == TripleDouble ? U"\"\"\"" : U"'''");
            if (close == std::u32string_view::npos) {
                line.paint(0, n, Theme::String);
                return;
            }
            i = close + 3;
            line.paint(0, i, Theme::String);
            state.open = None;
        }

        while (i < n) {
            char32_t ch = text[i];
            bool wordStart = i == 0 || text[i - 1] == U' ' || text[i - 1] == U'\t';

            if (line.at(i, spec.lineComment) && (!spec.commentAfterSpace || wordStart)) {
                line.paint(i, n, Theme::Comment);
                return;
            }
            if (line.at(i, spec.blockOpen)) {
                size_t close = text.find(spec.blockClose, i + spec.blockOpen.size());
                if (close == std::u32string_view::npos) {
                    line.paint(i, n, Theme::Comment);
                    state.open = BlockComment;
                    return;
                }
                size_t end = close + spec.blockClose.size();
                line.paint(i, end, Theme::Comment);
                i = end;
                continue;
            }
            if (spec.directives && ch == U'#' && line.skipSpaces(0) == i) {
                size_t j = line.skipSpaces(i + 1);
                while (j < n && identChar(text[j]))
                    ++j;
                line.paint(i, j, Theme::Keyword);
                // #include <file> reads like a string.
                size_t rest = line.skipSpaces(j);
                if (rest < n && text[rest] == U'<') {
                    size_t close = text.find(U'>', rest);
                    size_t end = close == std::u32string_view::npos ? n : close + 1;
                    line.paint(rest, end, Theme::String);
                    j = end;
                }
                i = j;
                continue;
            }
            if (spec.tripleQuotes && (ch == U'"' || ch == U'\'') && line.at(i, ch == U'"' ? U"\"\"\"" : U"'''")) {
                size_t close = text.find(ch == U'"' ? U"\"\"\"" : U"'''", i + 3);
                if (close == std::u32string_view::npos) {
                    line.paint(i, n, Theme::String);
                    state.open = ch == U'"' ? TripleDouble : TripleSingle;
                    return;
                }
                line.paint(i, close + 3, Theme::String);
                i = close + 3;
                continue;
            }
            if (spec.quotes.find(ch) != std::u32string_view::npos) {
                size_t end = line.stringEnd(i);
                size_t after = line.skipSpaces(end);
                bool key = spec.keys && after < n && text[after] == U':';
                line.paint(i, end, key ? Theme::Variable : Theme::String);
                i = end;
                continue;
            }
            if (spec.dollarVariables && ch == U'$' && i + 1 < n && (identStart(text[i + 1]) || text[i + 1] == U'{')) {
                size_t j = i + 1;
                if (text[j] == U'{') {
                    size_t close = text.find(U'}', j);
                    j = close == std::u32string_view::npos ? n : close + 1;
                }
                else {
                    while (j < n && identChar(text[j]))
                        ++j;
                }
                line.paint(i, j, Theme::Variable);
                i = j;
                continue;
            }
            if (digit(ch) && (i == 0 || !identChar(text[i - 1]))) {
                size_t j = i + 1;
                while (j < n && (identChar(text[j]) || text[j] == U'.'))
                    ++j;
                line.paint(i, j, Theme::Number);
                i = j;
                continue;
            }
            if (identStart(ch) || (ch == U'@' && &spec == &python && i + 1 < n && identStart(text[i + 1]))) {
                size_t j = i + 1;
                while (j < n && (identChar(text[j]) || (text[j] == U'.' && ch == U'@')))
                    ++j;
                std::u32string_view word = text.substr(i, j - i);
                size_t after = line.skipSpaces(j);
                if (ch == U'@')
                    line.paint(i, j, Theme::Function);
                else if (isWord(spec, word))
                    line.paint(i, j, Theme::Keyword);
                else if (spec.calls && after < n && text[after] == U'(')
                    line.paint(i, j, Theme::Function);
                i = j;
                continue;
            }
            ++i;
        }
    }
}

bool knownLanguage(std::u32string_view language)
{
    return specFor(language) != nullptr;
}

void highlightLine(std::u32string_view text, std::u32string_view language, HighlightState& state, std::vector<Color>& out)
{
    out.clear();
    const Spec* spec = specFor(language);
    if (!spec)
        return;

    out.assign(text.size(), Theme::CodeText);
    Line line{ text, out };
    if (spec == DiffSpec)
        diffLine(line);
    else
        codeLine(*spec, line, state);
}
