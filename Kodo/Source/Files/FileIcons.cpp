// Licensed under GPL-v3.0

#include "Files/FileIcons.h"

#include <cctype>
#include <string>

#include "Infrastructure/Paths.h"

namespace {

const unsigned kInfoColor = 0x519aba;
const unsigned kConfigColor = 0xd19a66;
const unsigned kCodeColor = 0xc586c0;
const unsigned kWebColor = 0xe5c07b;
const unsigned kDataColor = 0x98c379;
const unsigned kShellColor = 0x56b6c2;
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
    if (name == "makefile" || name == "gnumakefile") { text = "MK"; rgb = kCodeColor; return true; }
    if (name == "cmakelists.txt") { text = "CMAKE"; rgb = kCodeColor; return true; }
    if (name == "dockerfile" || name == "docker-compose" || name == "docker-compose.yml" || name == "docker-compose.yaml" || name == ".dockerignore") { text = "DOCK"; rgb = kShellColor; return true; }
    if (name == "license" || name == "licence" || name == "copying" || name == "notice" || name == "copyright"
        || name == "license.md" || name == "licence.md" || name == "copying.md" || name == "license.txt" || name == "licence.txt" || name == "copying.txt"
        || name == "notice.md" || name == "notice.txt" || name == "copyright.txt" || name.starts_with("license-") || name.starts_with("licence-")) { text = "LIC"; rgb = kDataColor; return true; }
    if (name == "readme" || has_suffix(name, "readme")) { text = "MD"; rgb = kInfoColor; return true; }
    if (name == "changelog" || name == "changes" || name == "history" || has_suffix(name, "changelog") || has_suffix(name, "changes") || has_suffix(name, "history")) { text = "LOG"; rgb = kInfoColor; return true; }
    if (name == "contributing" || has_suffix(name, "contributing")) { text = "CONTR"; rgb = kInfoColor; return true; }
    if (name == "security" || has_suffix(name, "security")) { text = "SEC"; rgb = kInfoColor; return true; }
    if (name == "code_of_conduct" || has_suffix(name, "code_of_conduct")) { text = "COC"; rgb = kInfoColor; return true; }
    if (name == "authors" || name == "contributors" || has_suffix(name, "authors") || has_suffix(name, "contributors")) { text = "AUTH"; rgb = kInfoColor; return true; }
    if (name == "support" || name == "faq" || name == "install" || name == "installation" || name == "developing" || name == "maintainers" || name == "roadmap") { text = "DOC"; rgb = kInfoColor; return true; }
    if (name == "codeowners" || name == "codeowners.md") { text = "OWN"; rgb = kConfigColor; return true; }
    if (name == "funding.yml") { text = "FUND"; rgb = kConfigColor; return true; }
    if (name == "gemfile" || name == "rakefile") { text = "RB"; rgb = kCodeColor; return true; }
    if (name == ".gitignore" || name == ".gitattributes" || name == ".gitmodules" || name == ".gitkeep" || name == ".gitconfig" || name == ".git-blame-ignore-revs" || name == ".mailmap") { text = "GIT"; rgb = kConfigColor; return true; }
    if (name == ".editorconfig") { text = "CFG"; rgb = kConfigColor; return true; }
    if (name == ".npmrc" || name == ".nvmrc" || name == ".yarnrc" || name == ".yarnrc.yml" || name == ".pnpmfile.cjs") { text = "NODE"; rgb = kDataColor; return true; }
    if (name == ".env" || name == ".env.example" || name == ".env.template" || name == ".envrc") { text = "ENV"; rgb = kConfigColor; return true; }
    if (name == "package-lock.json" || name == "npm-shrinkwrap.json") { text = "NPM"; rgb = kConfigColor; return true; }
    if (name == "yarn.lock") { text = "YARN"; rgb = kConfigColor; return true; }
    if (name == "pnpm-lock.yaml") { text = "PNPM"; rgb = kConfigColor; return true; }
    if (name == "cargo.lock") { text = "CARGO"; rgb = kConfigColor; return true; }
    if (name == "poetry.lock" || name == "pdm.lock" || name == "uv.lock") { text = "PY"; rgb = kConfigColor; return true; }
    if (name == "go.sum") { text = "GO"; rgb = kConfigColor; return true; }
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
        { ".cs", "C#", kCodeColor }, { ".csproj", "C#", kCodeColor }, { ".csx", "C#", kCodeColor },
        { ".sln", "SLN", kCodeColor }, { ".slnf", "SLN", kCodeColor }, { ".slnx", "SLN", kCodeColor },
        { ".vb", "VB", kCodeColor }, { ".vbproj", "VB", kCodeColor },
        { ".fs", "F#", kCodeColor }, { ".fsi", "F#", kCodeColor }, { ".fsx", "F#", kCodeColor }, { ".fsproj", "F#", kCodeColor },
        { ".vcxproj", "C++", kCodeColor }, { ".cpp", "C++", kCodeColor }, { ".cc", "C++", kCodeColor }, { ".cxx", "C++", kCodeColor }, { ".hpp", "C++", kCodeColor }, { ".hh", "C++", kCodeColor }, { ".hxx", "C++", kCodeColor }, { ".ixx", "C++", kCodeColor }, { ".cppm", "C++", kCodeColor }, { ".inl", "C++", kCodeColor }, { ".ipp", "C++", kCodeColor }, { ".tpp", "C++", kCodeColor },
        { ".c", "C", kCodeColor },
        { ".h", "H", kCodeColor },
        { ".xml", "XML", kWebColor },
        { ".axaml", "XAML", kWebColor }, { ".xaml", "XAML", kWebColor },
        { ".html", "HTML", kWebColor }, { ".htm", "HTML", kWebColor },
        { ".css", "CSS", kWebColor }, { ".scss", "CSS", kWebColor }, { ".less", "CSS", kWebColor }, { ".sass", "CSS", kWebColor },
        { ".json", "JSON", kConfigColor }, { ".jsonc", "JSON", kConfigColor }, { ".jsonl", "JSON", kConfigColor },
        { ".yaml", "YAML", kConfigColor }, { ".yml", "YAML", kConfigColor },
        { ".toml", "TOML", kConfigColor },
        { ".ini", "CFG", kConfigColor }, { ".cfg", "CFG", kConfigColor }, { ".conf", "CFG", kConfigColor }, { ".properties", "CFG", kConfigColor }, { ".editorconfig", "CFG", kConfigColor },
        { ".txt", "TXT", kInfoColor }, { ".rst", "TXT", kInfoColor }, { ".log", "TXT", kInfoColor },
        { ".adoc", "ASC", kInfoColor }, { ".asciidoc", "ASC", kInfoColor },
        { ".md", "MD", kInfoColor }, { ".markdown", "MD", kInfoColor },
        { ".tex", "TEX", kInfoColor },
        { ".pdf", "PDF", kInfoColor },
        { ".doc", "DOC", kInfoColor }, { ".docx", "DOC", kInfoColor }, { ".rtf", "DOC", kInfoColor }, { ".odt", "DOC", kInfoColor },
        { ".png", "PNG", kDataColor },
        { ".jpg", "JPG", kDataColor }, { ".jpeg", "JPG", kDataColor }, { ".jfif", "JPG", kDataColor },
        { ".gif", "GIF", kDataColor },
        { ".svg", "SVG", kDataColor },
        { ".ico", "ICO", kDataColor },
        { ".webp", "WBP", kDataColor },
        { ".bmp", "BMP", kDataColor },
        { ".tif", "TIF", kDataColor }, { ".tiff", "TIF", kDataColor },
        { ".ttf", "FONT", kDataColor }, { ".otf", "FONT", kDataColor }, { ".woff", "FONT", kDataColor }, { ".woff2", "FONT", kDataColor },
        { ".py", "PY", kCodeColor }, { ".pyw", "PY", kCodeColor }, { ".pyi", "PY", kCodeColor },
        { ".js", "JS", kWebColor }, { ".jsx", "JS", kWebColor }, { ".mjs", "JS", kWebColor }, { ".cjs", "JS", kWebColor },
        { ".ts", "TS", kWebColor }, { ".mts", "TS", kWebColor }, { ".cts", "TS", kWebColor },
        { ".tsx", "TSX", kWebColor },
        { ".vue", "UI", kWebColor }, { ".svelte", "UI", kWebColor },
        { ".astro", "ASTRO", kWebColor },
        { ".php", "PHP", kCodeColor },
        { ".java", "JAVA", kCodeColor },
        { ".gradle", "GRD", kCodeColor },
        { ".kt", "KT", kCodeColor }, { ".kts", "KT", kCodeColor },
        { ".swift", "SW", kCodeColor },
        { ".dart", "DART", kCodeColor },
        { ".scala", "SCLA", kCodeColor },
        { ".lua", "LUA", kCodeColor },
        { ".go", "GO", kCodeColor },
        { ".rs", "RS", kCodeColor },
        { ".m", "OBJC", kCodeColor }, { ".mm", "OBJC", kCodeColor },
        { ".rb", "RB", kCodeColor }, { ".gemspec", "RB", kCodeColor }, { ".rake", "RB", kCodeColor },
        { ".pl", "PL", kCodeColor }, { ".pm", "PL", kCodeColor },
        { ".hs", "HS", kCodeColor },
        { ".ex", "EX", kCodeColor }, { ".exs", "EX", kCodeColor },
        { ".erl", "ERL", kCodeColor },
        { ".clj", "CLJ", kCodeColor }, { ".cljs", "CLJ", kCodeColor },
        { ".ml", "ML", kCodeColor }, { ".mli", "ML", kCodeColor },
        { ".zig", "ZIG", kCodeColor },
        { ".nim", "NM", kCodeColor },
        { ".pas", "PAS", kCodeColor },
        { ".sh", "SH", kShellColor }, { ".zsh", "SH", kShellColor }, { ".bash", "SH", kShellColor }, { ".fish", "SH", kShellColor }, { ".ksh", "SH", kShellColor }, { ".csh", "SH", kShellColor },
        { ".bat", "BAT", kShellColor }, { ".cmd", "BAT", kShellColor },
        { ".ps1", "PS1", kShellColor }, { ".psm1", "PS1", kShellColor }, { ".psd1", "PS1", kShellColor },
        { ".sql", "DB", kDataColor }, { ".sqlite", "DB", kDataColor }, { ".db", "DB", kDataColor }, { ".sqlite3", "DB", kDataColor },
        { ".csv", "CSV", kDataColor }, { ".tsv", "CSV", kDataColor },
        { ".lock", "Lk", kConfigColor },
        { ".graphql", "GQL", kWebColor }, { ".gql", "GQL", kWebColor },
        { ".proto", "PROTO", kConfigColor },
        { ".cmake", "CMAKE", kCodeColor },
        { ".slint", "SLNT", kCodeColor },
        { ".exe", "EXE", kDefaultColor }, { ".msi", "EXE", kDefaultColor },
        { ".dll", "DLL", kDefaultColor },
        { ".zip", "ZIP", kDataColor }, { ".tar", "ZIP", kDataColor }, { ".gz", "ZIP", kDataColor }, { ".rar", "ZIP", kDataColor }, { ".7z", "ZIP", kDataColor }, { ".jar", "ZIP", kDataColor }, { ".nupkg", "ZIP", kDataColor }, { ".bz2", "ZIP", kDataColor }, { ".xz", "ZIP", kDataColor }, { ".zst", "ZIP", kDataColor }, { ".tgz", "ZIP", kDataColor }, { ".vsix", "ZIP", kDataColor },
        { ".mp3", "AUDIO", kDataColor }, { ".wav", "AUDIO", kDataColor }, { ".flac", "AUDIO", kDataColor }, { ".ogg", "AUDIO", kDataColor }, { ".m4a", "AUDIO", kDataColor }, { ".aac", "AUDIO", kDataColor },
        { ".mp4", "VIDEO", kDataColor }, { ".mkv", "VIDEO", kDataColor }, { ".mov", "VIDEO", kDataColor }, { ".webm", "VIDEO", kDataColor }, { ".avi", "VIDEO", kDataColor },
        { ".cu", "CUDA", kCodeColor }, { ".cuh", "CUDA", kCodeColor },
        { ".glsl", "GLSL", kCodeColor }, { ".vert", "GLSL", kCodeColor }, { ".frag", "GLSL", kCodeColor },
        { ".hlsl", "HLSL", kCodeColor },
        { ".wgsl", "WGSL", kCodeColor },
        { ".metal", "MTL", kCodeColor },
        { ".asm", "ASM", kCodeColor }, { ".s", "ASM", kCodeColor },
        { ".r", "R", kCodeColor },
        { ".jl", "JL", kCodeColor },
        { ".groovy", "GRVY", kCodeColor },
        { ".elm", "ELM", kCodeColor },
        { ".cr", "CR", kCodeColor },
        { ".sol", "SOL", kCodeColor },
        { ".f90", "F90", kCodeColor }, { ".f95", "F90", kCodeColor },
        { ".lisp", "LISP", kCodeColor }, { ".el", "LISP", kCodeColor },
        { ".scm", "SCM", kCodeColor },
        { ".sv", "SV", kCodeColor },
        { ".vhd", "VHDL", kCodeColor }, { ".vhdl", "VHDL", kCodeColor },
        { ".gd", "GD", kCodeColor },
        { ".ipynb", "NB", kCodeColor },
        { ".shine", "SHINE", kCodeColor },
        { ".mdx", "MDX", kWebColor },
        { ".cshtml", "RZR", kWebColor }, { ".razor", "RZR", kWebColor },
        { ".ejs", "TMPL", kWebColor }, { ".hbs", "TMPL", kWebColor }, { ".pug", "TMPL", kWebColor }, { ".twig", "TMPL", kWebColor },
        { ".wasm", "WASM", kWebColor },
        { ".env", "ENV", kConfigColor },
        { ".props", "PROP", kConfigColor }, { ".targets", "PROP", kConfigColor },
        { ".resx", "RESX", kConfigColor },
        { ".plist", "PLST", kConfigColor },
        { ".tf", "TF", kConfigColor }, { ".tfvars", "TF", kConfigColor },
        { ".hcl", "HCL", kConfigColor },
        { ".nix", "NIX", kConfigColor },
        { ".mk", "MAKE", kConfigColor },
        { ".ninja", "NNJA", kConfigColor },
        { ".nu", "NU", kShellColor },
        { ".org", "ORG", kInfoColor },
        { ".diff", "DIFF", kInfoColor }, { ".patch", "DIFF", kInfoColor },
        { ".xls", "XLS", kDataColor }, { ".xlsx", "XLS", kDataColor }, { ".ods", "XLS", kDataColor },
        { ".ppt", "PPT", kDataColor }, { ".pptx", "PPT", kDataColor },
        { ".parquet", "PQT", kDataColor },
        { ".avif", "AVIF", kDataColor },
        { ".heic", "HEIC", kDataColor },
        { ".psd", "PSD", kDataColor },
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
