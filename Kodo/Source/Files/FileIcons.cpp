// Licensed under GPL-v3.0

#include "Files/FileIcons.h"

#include <cctype>
#include <string>

#include "Infrastructure/Paths.h"

namespace {

const unsigned kDefaultColor = 0xa0a0a0;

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
    if (name == ".editorconfig") { text = "CFG"; rgb = 0x519aba; return true; }
    if (name == ".npmrc" || name == ".nvmrc" || name == ".yarnrc" || name == ".yarnrc.yml" || name == ".pnpmfile.cjs") { text = "NODE"; rgb = 0x339933; return true; }
    if (name == ".env" || name == ".env.example" || name == ".env.template" || name == ".envrc") { text = "ENV"; rgb = 0xecd53f; return true; }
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
    // Wire extensions in
    static const struct {
        const char* ext;
        const char* text;
        unsigned rgb;
    } kIcons[] = {
        { ".cs", "C#", 0x9b4f96 }, { ".csproj", "C#", 0x9b4f96 }, { ".csx", "C#", 0x9b4f96 },
        { ".sln", "SLN", 0x5c2d91 }, { ".slnf", "SLN", 0x5c2d91 }, { ".slnx", "SLN", 0x5c2d91 },
        { ".vb", "VB", 0x945db7 }, { ".vbproj", "VB", 0x945db7 },
        { ".fs", "F#", 0x378bba }, { ".fsi", "F#", 0x378bba }, { ".fsx", "F#", 0x378bba }, { ".fsproj", "F#", 0x378bba },
        { ".vcxproj", "C++", 0x659ad2 }, { ".cpp", "C++", 0x659ad2 }, { ".cc", "C++", 0x659ad2 }, { ".cxx", "C++", 0x659ad2 }, { ".hpp", "C++", 0x659ad2 }, { ".hh", "C++", 0x659ad2 }, { ".hxx", "C++", 0x659ad2 }, { ".ixx", "C++", 0x659ad2 }, { ".cppm", "C++", 0x659ad2 }, { ".inl", "C++", 0x659ad2 }, { ".ipp", "C++", 0x659ad2 }, { ".tpp", "C++", 0x659ad2 },
        { ".c", "C", 0xa8b9cc },
        { ".h", "H", 0x8ba6c1 },
        { ".xml", "XML", 0xf1662a },
        { ".axaml", "XAML", 0x2c89c7 }, { ".xaml", "XAML", 0x2c89c7 },
        { ".html", "HTML", 0xe34f26 }, { ".htm", "HTML", 0xe34f26 },
        { ".css", "CSS", 0x1572b6 }, { ".scss", "CSS", 0xcc6699 }, { ".less", "CSS", 0x5c84c6 }, { ".sass", "CSS", 0xcf649a },
        { ".json", "JSON", 0xfbc02d }, { ".jsonc", "JSON", 0xfbc02d }, { ".jsonl", "JSON", 0xfbc02d },
        { ".yaml", "YAML", 0xcb171e }, { ".yml", "YAML", 0xcb171e },
        { ".toml", "TOML", 0x9c4221 },
        { ".ini", "CFG", 0x9aa7b0 }, { ".cfg", "CFG", 0x9aa7b0 }, { ".conf", "CFG", 0x9aa7b0 }, { ".properties", "CFG", 0x9aa7b0 }, { ".editorconfig", "CFG", 0x519aba },
        { ".txt", "TXT", 0x9aa7b0 }, { ".rst", "TXT", 0x9aa7b0 }, { ".log", "TXT", 0x9aa7b0 },
        { ".adoc", "ASC", 0x9aa7b0 }, { ".asciidoc", "ASC", 0x9aa7b0 },
        { ".md", "MD", 0x519aba }, { ".markdown", "MD", 0x519aba },
        { ".tex", "TEX", 0x3b9c9c },
        { ".pdf", "PDF", 0xec1c24 },
        { ".doc", "DOC", 0x2b579a }, { ".docx", "DOC", 0x2b579a }, { ".rtf", "DOC", 0x2b579a }, { ".odt", "DOC", 0x0e85cd },
        { ".png", "PNG", 0x98c379 },
        { ".jpg", "JPG", 0x98c379 }, { ".jpeg", "JPG", 0x98c379 }, { ".jfif", "JPG", 0x98c379 },
        { ".gif", "GIF", 0x98c379 },
        { ".svg", "SVG", 0xffb13b },
        { ".ico", "ICO", 0x98c379 },
        { ".webp", "WBP", 0x98c379 },
        { ".bmp", "BMP", 0x98c379 },
        { ".tif", "TIF", 0x98c379 }, { ".tiff", "TIF", 0x98c379 },
        { ".ttf", "FONT", 0x98c379 }, { ".otf", "FONT", 0x98c379 }, { ".woff", "FONT", 0x98c379 }, { ".woff2", "FONT", 0x98c379 },
        { ".py", "PY", 0x3776ab }, { ".pyw", "PY", 0x3776ab }, { ".pyi", "PY", 0x3776ab },
        { ".js", "JS", 0xf7df1e }, { ".jsx", "JS", 0xf7df1e }, { ".mjs", "JS", 0xf7df1e }, { ".cjs", "JS", 0xf7df1e },
        { ".ts", "TS", 0x3178c6 }, { ".mts", "TS", 0x3178c6 }, { ".cts", "TS", 0x3178c6 },
        { ".tsx", "TSX", 0x3178c6 },
        { ".vue", "UI", 0x4fc08d }, { ".svelte", "UI", 0xff3e00 },
        { ".astro", "ASTRO", 0xff5d01 },
        { ".php", "PHP", 0x777bb4 },
        { ".java", "JAVA", 0xe76f00 },
        { ".gradle", "GRD", 0x1ba39c },
        { ".kt", "KT", 0x7f52ff }, { ".kts", "KT", 0x7f52ff },
        { ".swift", "SW", 0xf05138 },
        { ".dart", "DART", 0x0175c2 },
        { ".scala", "SCLA", 0xdc322f },
        { ".lua", "LUA", 0x3d7bd9 },
        { ".go", "GO", 0x00add8 },
        { ".rs", "RS", 0xce422b },
        { ".m", "OBJC", 0x438eff }, { ".mm", "OBJC", 0x438eff },
        { ".rb", "RB", 0xcc342d }, { ".gemspec", "RB", 0xcc342d }, { ".rake", "RB", 0xcc342d },
        { ".pl", "PL", 0x4a5fa5 }, { ".pm", "PL", 0x4a5fa5 },
        { ".hs", "HS", 0x7a5fb0 },
        { ".ex", "EX", 0x7b54c6 }, { ".exs", "EX", 0x7b54c6 },
        { ".erl", "ERL", 0xa90533 },
        { ".clj", "CLJ", 0x5881d8 }, { ".cljs", "CLJ", 0x5881d8 },
        { ".ml", "ML", 0xec6813 }, { ".mli", "ML", 0xec6813 },
        { ".zig", "ZIG", 0xf7a41d },
        { ".nim", "NM", 0xffc200 },
        { ".pas", "PAS", 0x2e6da4 },
        { ".sh", "SH", 0x4eaa25 }, { ".zsh", "SH", 0x4eaa25 }, { ".bash", "SH", 0x4eaa25 }, { ".fish", "SH", 0x4eaa25 }, { ".ksh", "SH", 0x4eaa25 }, { ".csh", "SH", 0x4eaa25 },
        { ".bat", "BAT", 0x89e051 }, { ".cmd", "BAT", 0x89e051 },
        { ".ps1", "PS1", 0x5391fe }, { ".psm1", "PS1", 0x5391fe }, { ".psd1", "PS1", 0x5391fe },
        { ".sql", "DB", 0x4479a1 }, { ".sqlite", "DB", 0x4479a1 }, { ".db", "DB", 0x4479a1 }, { ".sqlite3", "DB", 0x4479a1 },
        { ".csv", "CSV", 0x217346 }, { ".tsv", "CSV", 0x217346 },
        { ".lock", "Lk", 0xa0a0a0 },
        { ".graphql", "GQL", 0xe10098 }, { ".gql", "GQL", 0xe10098 },
        { ".proto", "PROTO", 0x4285f4 },
        { ".cmake", "CMAKE", 0x0e7fc0 },
        { ".slint", "SLNT", 0x2379f4 },
        { ".exe", "EXE", kDefaultColor }, { ".msi", "EXE", kDefaultColor },
        { ".dll", "DLL", kDefaultColor },
        { ".zip", "ZIP", 0x98c379 }, { ".tar", "ZIP", 0x98c379 }, { ".gz", "ZIP", 0x98c379 }, { ".rar", "ZIP", 0x98c379 }, { ".7z", "ZIP", 0x98c379 }, { ".jar", "ZIP", 0x98c379 }, { ".nupkg", "ZIP", 0x98c379 }, { ".bz2", "ZIP", 0x98c379 }, { ".xz", "ZIP", 0x98c379 }, { ".zst", "ZIP", 0x98c379 }, { ".tgz", "ZIP", 0x98c379 }, { ".vsix", "ZIP", 0x98c379 },
        { ".mp3", "AUDIO", 0x98c379 }, { ".wav", "AUDIO", 0x98c379 }, { ".flac", "AUDIO", 0x98c379 }, { ".ogg", "AUDIO", 0x98c379 }, { ".m4a", "AUDIO", 0x98c379 }, { ".aac", "AUDIO", 0x98c379 },
        { ".mp4", "VIDEO", 0x98c379 }, { ".mkv", "VIDEO", 0x98c379 }, { ".mov", "VIDEO", 0x98c379 }, { ".webm", "VIDEO", 0x98c379 }, { ".avi", "VIDEO", 0x98c379 },
        { ".cu", "CUDA", 0x76b900 }, { ".cuh", "CUDA", 0x76b900 },
        { ".glsl", "GLSL", 0x5586a4 }, { ".vert", "GLSL", 0x5586a4 }, { ".frag", "GLSL", 0x5586a4 },
        { ".hlsl", "HLSL", 0x6e9bd1 },
        { ".wgsl", "WGSL", 0x9b79d1 },
        { ".metal", "MTL", 0x9aa7b0 },
        { ".asm", "ASM", 0x8c9ead }, { ".s", "ASM", 0x8c9ead },
        { ".r", "R", 0x276dc3 },
        { ".jl", "JL", 0x9558b2 },
        { ".groovy", "GRVY", 0x4298b8 },
        { ".elm", "ELM", 0x60b5cc },
        { ".cr", "CR", 0xc8c8c8 },
        { ".sol", "SOL", 0xa0a0a0 },
        { ".f90", "F90", 0x734f96 }, { ".f95", "F90", 0x734f96 },
        { ".lisp", "LISP", 0x8e7cc3 }, { ".el", "LISP", 0x8e7cc3 },
        { ".scm", "SCM", 0x8e7cc3 },
        { ".sv", "SV", 0xda4c4c },
        { ".vhd", "VHDL", 0xa074c4 }, { ".vhdl", "VHDL", 0xa074c4 },
        { ".gd", "GD", 0x478cbf },
        { ".ipynb", "NB", 0xf37626 },
        { ".shine", "SHINE", 0xf7df1e },
        { ".mdx", "MDX", 0x519aba },
        { ".cshtml", "RZR", 0x512bd4 }, { ".razor", "RZR", 0x512bd4 },
        { ".ejs", "TMPL", 0xe5a50a }, { ".hbs", "TMPL", 0xe5a50a }, { ".pug", "TMPL", 0xe5a50a }, { ".twig", "TMPL", 0xe5a50a },
        { ".wasm", "WASM", 0x654ff0 },
        { ".env", "ENV", 0xecd53f },
        { ".props", "PROP", 0x9b4f96 }, { ".targets", "PROP", 0x9b4f96 },
        { ".resx", "RESX", 0x512bd4 },
        { ".plist", "PLST", 0x5ac8fa },
        { ".tf", "TF", 0x7b42bc }, { ".tfvars", "TF", 0x7b42bc },
        { ".hcl", "HCL", 0x844fba },
        { ".nix", "NIX", 0x5277c3 },
        { ".mk", "MAKE", 0x6ca142 },
        { ".ninja", "NNJA", 0x4a6fa5 },
        { ".nu", "NU", 0x2e9bd6 },
        { ".org", "ORG", 0x77aa99 },
        { ".diff", "DIFF", 0x7e9aa6 }, { ".patch", "DIFF", 0x7e9aa6 },
        { ".xls", "XLS", 0x217346 }, { ".xlsx", "XLS", 0x217346 }, { ".ods", "XLS", 0x217346 },
        { ".ppt", "PPT", 0xd24726 }, { ".pptx", "PPT", 0xd24726 },
        { ".parquet", "PQT", 0x4b8bbe },
        { ".avif", "AVIF", 0x98c379 },
        { ".heic", "HEIC", 0x98c379 },
        { ".psd", "PSD", 0x31a8ff },
        { ".so", "LIB", kDefaultColor }, { ".dylib", "LIB", kDefaultColor }, { ".lib", "LIB", kDefaultColor }, { ".a", "LIB", kDefaultColor },
        { ".obj", "OBJ", kDefaultColor }, { ".o", "OBJ", kDefaultColor },
        { ".pdb", "PDB", kDefaultColor },
        { ".bin", "BIN", kDefaultColor },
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
