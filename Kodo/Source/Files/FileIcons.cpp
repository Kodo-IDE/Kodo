// Licensed under GPL-v3.0

#include "Files/FileIcons.h"

#include <cctype>
#include <string>

#include "Infrastructure/Paths.h"

namespace {

const unsigned kDefaultColor = 0x9da5b4;

std::string lower_text(const std::string& text)
{
    std::string out = text;
    for (char& c : out) {
        c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    }
    return out;
}

bool has_suffix(const std::string& name, const std::string& stem)
{
    return name.starts_with(stem + ".") || name.starts_with(stem + "-") || name.starts_with(stem + "_");
}

bool named_icon(const std::string& name, std::string& text, unsigned& rgb)
{
    if (name == "makefile" || name == "gnumakefile") { text = "MK"; rgb = 0x6ca142; return true; }
    if (name == "cmakelists.txt") { text = "CMAKE"; rgb = 0x0e7fc0; return true; }
    if (name == "dockerfile" || name == "docker-compose" || name == "docker-compose.yml" || name == "docker-compose.yaml" || name == ".dockerignore") { text = "DOCK"; rgb = 0x2496ed; return true; }
    if (name == "license" || name == "licence" || name == "copying" || name == "notice" || name == "copyright"
        || name == "license.md" || name == "licence.md" || name == "copying.md" || name == "license.txt" || name == "licence.txt" || name == "copying.txt"
        || name == "notice.md" || name == "notice.txt" || name == "copyright.txt" || name.starts_with("license-") || name.starts_with("licence-")) { text = "LIC"; rgb = 0x98c379; return true; }
    if (name == "readme" || has_suffix(name, "readme")) { text = "MD"; rgb = 0x519aba; return true; }
    if (name == "changelog" || name == "changes" || name == "history" || has_suffix(name, "changelog") || has_suffix(name, "changes") || has_suffix(name, "history")) { text = "LOG"; rgb = 0x519aba; return true; }
    if (name == "contributing" || has_suffix(name, "contributing")) { text = "CONTR"; rgb = 0x519aba; return true; }
    if (name == "security" || has_suffix(name, "security")) { text = "SEC"; rgb = 0x519aba; return true; }
    if (name == "code_of_conduct" || has_suffix(name, "code_of_conduct")) { text = "COC"; rgb = 0x519aba; return true; }
    if (name == "authors" || name == "contributors" || has_suffix(name, "authors") || has_suffix(name, "contributors")) { text = "AUTH"; rgb = 0x519aba; return true; }
    if (name == "support" || name == "faq" || name == "install" || name == "installation" || name == "developing" || name == "maintainers" || name == "roadmap") { text = "DOC"; rgb = 0x519aba; return true; }
    if (name == "codeowners" || name == "codeowners.md") { text = "OWN"; rgb = 0xf05032; return true; }
    if (name == "funding.yml") { text = "FUND"; rgb = 0xea4aaa; return true; }
    if (name == "gemfile" || name == "rakefile") { text = "RB"; rgb = 0xcc342d; return true; }
    if (name == ".gitignore" || name == ".gitattributes" || name == ".gitmodules" || name == ".gitkeep" || name == ".gitconfig" || name == ".git-blame-ignore-revs" || name == ".mailmap") { text = "GIT"; rgb = 0xf05032; return true; }
    if (name == ".editorconfig") { text = "CFG"; rgb = 0x6d8086; return true; }
    if (name == ".npmrc" || name == ".nvmrc" || name == ".yarnrc" || name == ".yarnrc.yml" || name == ".pnpmfile.cjs") { text = "NODE"; rgb = 0x339933; return true; }
    if (name == ".env" || name == ".env.example" || name == ".env.template") { text = "ENV"; rgb = 0xe5d559; return true; }
    if (name == ".envrc") { text = "ENV"; rgb = 0xe5d559; return true; }
    if (name == "package-lock.json" || name == "npm-shrinkwrap.json") { text = "NPM"; rgb = 0xcb3837; return true; }
    if (name == "yarn.lock") { text = "YARN"; rgb = 0x2c8ebb; return true; }
    if (name == "pnpm-lock.yaml") { text = "PNPM"; rgb = 0xf69220; return true; }
    if (name == "cargo.lock") { text = "CARGO"; rgb = 0xce422b; return true; }
    if (name == "poetry.lock" || name == "pdm.lock" || name == "uv.lock") { text = "PY"; rgb = 0x3776ab; return true; }
    if (name == "go.sum") { text = "GO"; rgb = 0x00add8; return true; }
    return false;
}

void extension_icon(const std::string& ext, std::string& text, unsigned& rgb)
{
    // Wire logos that come from extensions in later
    static const struct {
        const char* ext;
        const char* text;
        unsigned rgb;
    } kIcons[] = {
        { ".cs", "C#", 0x7355dd }, { ".csproj", "C#", 0x7355dd }, { ".csx", "C#", 0x7355dd },
        { ".sln", "SLN", 0x854cc7 }, { ".slnf", "SLN", 0x854cc7 }, { ".slnx", "SLN", 0x854cc7 },
        { ".vb", "VB", 0x945db7 }, { ".vbproj", "VB", 0x945db7 },
        { ".fs", "F#", 0x378bba }, { ".fsi", "F#", 0x378bba }, { ".fsx", "F#", 0x378bba }, { ".fsproj", "F#", 0x378bba },
        { ".vcxproj", "C++", 0x00599c }, { ".cpp", "C++", 0x00599c }, { ".cc", "C++", 0x00599c }, { ".cxx", "C++", 0x00599c }, { ".hpp", "C++", 0x00599c }, { ".hh", "C++", 0x00599c }, { ".hxx", "C++", 0x00599c }, { ".ixx", "C++", 0x00599c }, { ".cppm", "C++", 0x00599c }, { ".inl", "C++", 0x00599c }, { ".ipp", "C++", 0x00599c }, { ".tpp", "C++", 0x00599c },
        { ".c", "C", 0xa8b9cc },
        { ".h", "C++", 0x00599c },
        { ".xml", "XML", 0x005fad },
        { ".axaml", "AXAML", 0x0c54c2 },
        { ".xaml", "XAML", 0x0c54c2 },
        { ".html", "HTML", 0xe34f26 }, { ".htm", "HTML", 0xe34f26 },
        { ".css", "CSS", 0x663399 }, { ".scss", "SCSS", 0x663399 }, { ".less", "Less", 0x663399 }, { ".sass", "Sass", 0x663399 },
        { ".json", "JSON", 0xcbcb41 }, { ".jsonc", "JSON", 0xcbcb41 }, { ".jsonl", "JSON", 0xcbcb41 },
        { ".yaml", "YAML", 0xcbcb41 }, { ".yml", "YAML", 0xcbcb41 },
        { ".toml", "TOML", 0xcbcb41 },
        { ".ini", "Config", 0x6d8086 }, { ".cfg", "Config", 0x6d8086 }, { ".conf", "Config", 0x6d8086 }, { ".properties", "Config", 0x6d8086 }, { ".editorconfig", "Config", 0x6d8086 },
        { ".txt", "Text", 0x9da5b4 }, { ".rst", "Text", 0x9da5b4 }, { ".log", "Text", 0x9da5b4 },
        { ".adoc", "ASC", 0xe40046 }, { ".asciidoc", "ASC", 0xe40046 },
        { ".md", "MD", 0x519aba }, { ".markdown", "MD", 0x519aba },
        { ".tex", "TeX", 0x3d6117 },
        { ".pdf", "PDF", 0xec1c24 },
        { ".doc", "DOC", 0x2b579a }, { ".docx", "DOC", 0x2b579a }, { ".rtf", "DOC", 0x2b579a }, { ".odt", "DOC", 0x2b579a },
        { ".png", "PNG", 0xa074c4 },
        { ".jpg", "JPG", 0x26a69a }, { ".jpeg", "JPG", 0x26a69a }, { ".jfif", "JPG", 0x26a69a },
        { ".gif", "GIF", 0xe91e63 },
        { ".svg", "SVG", 0xffb13b },
        { ".ico", "ICO", 0xcbcb41 },
        { ".webp", "WebP", 0x4c8bf5 },
        { ".bmp", "BMP", 0x7e8ce0 },
        { ".tif", "TIF", 0x5c9dc0 }, { ".tiff", "TIF", 0x5c9dc0 },
        { ".ttf", "FONT", 0xef5350 }, { ".otf", "FONT", 0xef5350 }, { ".woff", "FONT", 0xef5350 }, { ".woff2", "FONT", 0xef5350 },
        { ".py", "Python", 0xffd43b }, { ".pyw", "Python", 0xffd43b }, { ".pyi", "Python", 0xffd43b },
        { ".js", "JS", 0xf7df1e }, { ".jsx", "JS", 0xf7df1e }, { ".mjs", "JS", 0xf7df1e }, { ".cjs", "JS", 0xf7df1e },
        { ".ts", "TS", 0x3178c6 }, { ".mts", "TS", 0x3178c6 }, { ".cts", "TS", 0x3178c6 },
        { ".tsx", "TS", 0x3178c6 },
        { ".vue", "Vue", 0x41b883 }, { ".svelte", "Svelte", 0x41b883 },
        { ".astro", "Astro", 0xff5a03 },
        { ".php", "PHP", 0x777bb4 },
        { ".java", "Java", 0xb07219 },
        { ".gradle", "Gradle", 0x02303a },
        { ".kt", "Kotlin", 0x7f52ff }, { ".kts", "Kotlin", 0x7f52ff },
        { ".swift", "Swift", 0xf05138 },
        { ".dart", "Dart", 0x0175c2 },
        { ".scala", "Scala", 0xdc322f },
        { ".lua", "Lua", 0x000080 },
        { ".go", "Go", 0x00add8 },
        { ".rs", "Rust", 0xdea584 },
        { ".m", "ObjC", 0x438eff }, { ".mm", "ObjC", 0x438eff },
        { ".rb", "Ruby", 0xcc342d }, { ".gemspec", "Ruby", 0xcc342d }, { ".rake", "Ruby", 0xcc342d },
        { ".pl", "Perl", 0x0073a1 }, { ".pm", "Perl", 0x0073a1 },
        { ".coffee", "COFFEE", 0x244776 },
        { ".hs", "HS", 0x5d4f85 },
        { ".ex", "Elixir", 0x8847b9 }, { ".exs", "Elixir", 0x8847b9 },
        { ".erl", "Erlang", 0xa90533 },
        { ".clj", "CLJ", 0x5881d8 }, { ".cljs", "CLJ", 0x5881d8 }, { ".cljc", "CLJ", 0x5881d8 },
        { ".ml", "OCaml", 0xec6813 }, { ".mli", "OCaml", 0xec6813 },
        { ".zig", "Zig", 0xf7a41d },
        { ".nim", "Nim", 0xffe953 },
        { ".pas", "Pascal", 0xe3f171 },
        { ".sh", "Shell", 0x4eaa25 }, { ".zsh", "Shell", 0x4eaa25 }, { ".bash", "Shell", 0x4eaa25 }, { ".fish", "Shell", 0x4eaa25 }, { ".ksh", "Shell", 0x4eaa25 }, { ".csh", "Shell", 0x4eaa25 },
        { ".bat", "Batch", 0xc1f12e }, { ".cmd", "Batch", 0xc1f12e },
        { ".ps1", "PS1", 0x5391fe }, { ".psm1", "PS1", 0x5391fe }, { ".psd1", "PS1", 0x5391fe },
        { ".sql", "DB", 0xe38c00 }, { ".sqlite", "DB", 0xe38c00 }, { ".db", "DB", 0xe38c00 }, { ".sqlite3", "DB", 0xe38c00 },
        { ".csv", "CSV", 0x237346 }, { ".tsv", "CSV", 0x237346 },
        { ".lock", "Lock", 0xbbbbbb },
        { ".graphql", "GQL", 0xe10098 }, { ".gql", "GQL", 0xe10098 },
        { ".proto", "PROTO", 0x4285f4 },
        { ".cmake", "CMake", 0x0e7fc0 },
        { ".slint", "Slint", 0x2379f4 },
        { ".exe", "EXE", 0x00a4ef }, { ".msi", "EXE", 0x00a4ef },
        { ".deb", "PKG", 0xa80030 }, { ".rpm", "PKG", 0xa80030 },
        { ".dll", "DLL", 0x8a8f98 },
        { ".zip", "ZIP", 0xafb42b }, { ".tar", "ZIP", 0xafb42b }, { ".gz", "ZIP", 0xafb42b }, { ".rar", "ZIP", 0xafb42b }, { ".7z", "ZIP", 0xafb42b }, { ".jar", "ZIP", 0xafb42b }, { ".nupkg", "ZIP", 0xafb42b }, { ".bz2", "ZIP", 0xafb42b }, { ".xz", "ZIP", 0xafb42b }, { ".zst", "ZIP", 0xafb42b }, { ".tgz", "ZIP", 0xafb42b }, { ".whl", "ZIP", 0xafb42b }, { ".apk", "ZIP", 0xafb42b }, { ".vsix", "ZIP", 0xafb42b },
        { ".mp3", "AUDIO", 0xee7752 }, { ".wav", "AUDIO", 0xee7752 }, { ".flac", "AUDIO", 0xee7752 }, { ".ogg", "AUDIO", 0xee7752 }, { ".m4a", "AUDIO", 0xee7752 }, { ".aac", "AUDIO", 0xee7752 },
        { ".mp4", "VIDEO", 0xfd971f }, { ".mkv", "VIDEO", 0xfd971f }, { ".mov", "VIDEO", 0xfd971f }, { ".webm", "VIDEO", 0xfd971f }, { ".avi", "VIDEO", 0xfd971f },
        { ".cu", "CUDA", 0x76b900 }, { ".cuh", "CUDA", 0x76b900 },
        { ".glsl", "GLSL", 0x5586a4 }, { ".vert", "GLSL", 0x5586a4 }, { ".frag", "GLSL", 0x5586a4 },
        { ".hlsl", "HLSL", 0x6e9bd1 },
        { ".wgsl", "WGSL", 0x9b79d1 },
        { ".metal", "Metal", 0x9aa7b0 },
        { ".asm", "ASM", 0x6e4c13 }, { ".s", "ASM", 0x6e4c13 },
        { ".r", "R", 0x276dc3 }, { ".rmd", "R", 0x276dc3 },
        { ".jl", "Julia", 0x9558b2 },
        { ".groovy", "Groovy", 0x4298b8 },
        { ".elm", "Elm", 0x60b5cc },
        { ".cr", "CR", 0xc8c8c8 },
        { ".sol", "SOL", 0xa0a0a0 },
        { ".f90", "F90", 0x734f96 }, { ".f95", "F90", 0x734f96 },
        { ".lisp", "LISP", 0x8e7cc3 }, { ".el", "LISP", 0x8e7cc3 },
        { ".scm", "Scheme", 0x8e7cc3 },
        { ".sv", "SV", 0xda4c4c },
        { ".vhd", "VHDL", 0xa074c4 }, { ".vhdl", "VHDL", 0xa074c4 },
        { ".gd", "GD", 0x478cbf },
        { ".ipynb", "NB", 0xf37626 },
        { ".shine", "Shine", 0xffcf00 },
        { ".mdx", "MDX", 0x519aba },
        { ".cshtml", "Razor", 0x512bd4 }, { ".razor", "Razor", 0x512bd4 },
        { ".ejs", "TPL", 0xf7931e }, { ".hbs", "TPL", 0xf7931e }, { ".handlebars", "TPL", 0xf7931e }, { ".pug", "TPL", 0xf7931e }, { ".jade", "TPL", 0xf7931e }, { ".twig", "TPL", 0xf7931e },
        { ".wasm", "WASM", 0x654ff0 },
        { ".env", "ENV", 0xe5d559 },
        { ".ai", "AI", 0xff9a00 },
        { ".nova", "Nova", 0x8300ff },
        { ".props", "PROP", 0x9b4f96 }, { ".targets", "PROP", 0x9b4f96 },
        { ".resx", "RESX", 0x512bd4 },
        { ".plist", "PList", 0x5ac8fa },
        { ".tf", "TF", 0x7b42bc }, { ".tfvars", "TF", 0x7b42bc },
        { ".hcl", "HCL", 0x844fba },
        { ".nix", "NIX", 0x5277c3 },
        { ".mk", "Make", 0x6ca142 },
        { ".ninja", "Ninja", 0x4a6fa5 },
        { ".nu", "NU", 0x2e9bd6 },
        { ".org", "ORG", 0x77aa99 },
        { ".diff", "Diff", 0x7e9aa6 }, { ".patch", "Diff", 0x7e9aa6 },
        { ".xls", "XLS", 0x217346 }, { ".xlsx", "XLS", 0x217346 }, { ".ods", "XLS", 0x217346 },
        { ".ppt", "PPT", 0xd24726 }, { ".pptx", "PPT", 0xd24726 }, { ".odp", "PPT", 0xd24726 },
        { ".parquet", "PQT", 0x4b8bbe },
        { ".avif", "AVIF", 0x98c379 },
        { ".heic", "HEIC", 0x8e8e93 }, { ".heif", "HEIC", 0x8e8e93 },
        { ".psd", "PSD", 0x31a8ff },
        { ".so", "LIB", kDefaultColor }, { ".dylib", "LIB", kDefaultColor }, { ".lib", "LIB", kDefaultColor }, { ".a", "LIB", kDefaultColor },
        { ".obj", "Object", kDefaultColor }, { ".o", "Object", kDefaultColor },
        { ".pdb", "PDB", kDefaultColor },
        { ".bin", "BIN", kDefaultColor },
        { ".p", "Pascal", 0xe3f171 }, { ".pp", "Pascal", 0xe3f171 },
        { ".ada", "Ada", 0x02f88c }, { ".adb", "Ada", 0x02f88c }, { ".ads", "Ada", 0x02f88c },
        { ".d", "D", 0x427819 }, { ".di", "D", 0x427819 }, { ".dd", "D", 0xb03931 },
    };
    for (const auto& item : kIcons) {
        if (ext == item.ext) {
            text = item.text;
            rgb = item.rgb;
            return;
        }
    }
    text.clear();
    rgb = kDefaultColor;
}

}

FileIcon file_icon_for(const std::filesystem::path& path, bool is_directory, bool expanded)
{
    (void)expanded;
    FileIcon icon;
    if (is_directory) {
        icon.text.clear();
        return icon;
    }

    const std::string name = lower_text(path_to_utf8(path.filename()));
    if (named_icon(name, icon.text, icon.rgb)) {
        return icon;
    }

    const size_t dot = name.rfind('.');
    if (dot != std::string::npos) {
        extension_icon(name.substr(dot), icon.text, icon.rgb);
    }

    if (icon.text.empty() && name == ".kox") {
        icon.text = "KOX";
        icon.rgb = 0x8c00ff;
    }

    if (icon.text.empty()) {
        if (dot != std::string::npos && dot + 1 < name.size()) {
            std::string fallback = path_to_utf8(path.extension());
            if (fallback.size() > 1) {
                fallback.erase(0, 1);
            }
            for (char& c : fallback) {
                c = static_cast<char>(std::toupper(static_cast<unsigned char>(c)));
            }
            icon.text = fallback.substr(0, 4);
        } else {
            icon.text = "TXT";
        }
        icon.rgb = kDefaultColor;
    }
    return icon;
}
