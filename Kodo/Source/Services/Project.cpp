// Licensed under GPL-v3.0

#include "Services/Project.h"

#include <algorithm>
#include <cctype>
#include <optional>
#include <string>
#include <system_error>
#include <vector>

#include "Infrastructure/Paths.h"

namespace {

struct Marker {
    std::string kind;
    std::string badge;
    int priority = 1;
};

std::string lower_text(const std::string& text)
{
    std::string out = text;
    for (char& c : out) {
        c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    }
    return out;
}

std::string quote_arg(const std::filesystem::path& path)
{
    return "\"" + path_to_utf8(path) + "\"";
}

std::optional<Marker> marker_for(const std::filesystem::path& path, bool is_dir)
{
    const std::string name = lower_text(path_to_utf8(path.filename()));
    const std::string ext = lower_text(path_to_utf8(path.extension()));

    if (!is_dir) {
        if (name == "cmakelists.txt") return Marker{ "cmake", "CMAKE", 1 };
        if (ext == ".sln" || ext == ".slnx") return Marker{ "dotnet-solution", "NET", 0 };
        if (ext == ".csproj" || ext == ".fsproj" || ext == ".vbproj") return Marker{ "dotnet", "NET", 1 };
        if (ext == ".vcxproj") return Marker{ "msbuild", "MSB", 2 };
        if (name == "cargo.toml") return Marker{ "cargo", "CARGO", 1 };
        if (name == "go.mod") return Marker{ "go", "GO", 1 };
        if (name == "package.json") return Marker{ "node", "NODE", 2 };
        if (name == "deno.json" || name == "deno.jsonc") return Marker{ "deno", "DENO", 2 };
        if (name == "pom.xml") return Marker{ "maven", "MVN", 1 };
        if (name == "build.gradle" || name == "build.gradle.kts") return Marker{ "gradle", "GRAD", 1 };
        if (name == "pyproject.toml" || name == "setup.py" || name == "requirements.txt" || name == "pipfile") return Marker{ "python", "PY", 2 };
        if (name == "makefile" || name == "gnumakefile") return Marker{ "make", "MAKE", 2 };
        if (name == "package.swift") return Marker{ "swift", "SWIFT", 1 };
        if (name == "pubspec.yaml") return Marker{ "dart", "DART", 1 };
        if (name == "composer.json") return Marker{ "php", "PHP", 2 };
        if (name == "gemfile") return Marker{ "ruby", "RB", 2 };
        if (name == "mix.exs") return Marker{ "elixir", "EX", 2 };
        if (name == "stack.yaml" || ext == ".cabal") return Marker{ "haskell", "HS", 2 };
    } else if (ext == ".xcodeproj") {
        return Marker{ "xcode", "XCODE", 2 };
    }
    return std::nullopt;
}

bool ignored_dir(const std::string& name)
{
    static const char* kIgnored[] = {
        ".git", ".vs", ".idea", "node_modules", "bin", "obj", "build", "dist", "out", "target",
        "vendor", ".venv", "venv", "__pycache__", ".next", ".nuxt", ".cache"
    };
    const std::string low = lower_text(name);
    for (const char* item : kIgnored) {
        if (low == item) {
            return true;
        }
    }
    return false;
}

std::string normalize_key(const std::filesystem::path& path)
{
    std::error_code ec;
    std::filesystem::path absolute = std::filesystem::weakly_canonical(path, ec);
    if (ec) {
        absolute = path.lexically_normal();
    }
    return lower_text(path_to_utf8(absolute));
}

bool is_within(const std::filesystem::path& child, const std::filesystem::path& parent)
{
    const std::string c = normalize_key(child);
    const std::string p = normalize_key(parent);
    if (c == p) {
        return true;
    }
    if (c.size() <= p.size()) {
        return false;
    }
    if (c.compare(0, p.size(), p) != 0) {
        return false;
    }
    return c[p.size()] == '/' || c[p.size()] == '\\';
}

struct Candidate {
    std::filesystem::path file;
    std::filesystem::path root;
    Marker marker;
    int depth = 0;
};

void scan_directory_markers(const std::filesystem::path& dir, int depth, std::vector<Candidate>& out)
{
    std::error_code ec;
    std::filesystem::directory_iterator it(dir, std::filesystem::directory_options::skip_permission_denied, ec);
    for (; !ec && it != std::filesystem::directory_iterator(); it.increment(ec)) {
        const std::filesystem::directory_entry& entry = *it;
        std::error_code entry_ec;
        const std::string name = path_to_utf8(entry.path().filename());
        if (name.empty()) {
            continue;
        }
        const bool is_dir = entry.is_directory(entry_ec);
        if (entry_ec) {
            continue;
        }
        if (is_dir && ignored_dir(name)) {
            continue;
        }
        auto marker = marker_for(entry.path(), is_dir);
        if (marker.has_value()) {
            out.push_back(Candidate{ entry.path(), dir, *marker, depth });
        }
    }
}

void scan_recursive(const std::filesystem::path& dir, int depth, std::vector<Candidate>& out)
{
    scan_directory_markers(dir, depth, out);
    if (depth >= 10) {
        return;
    }
    std::error_code ec;
    std::vector<std::filesystem::path> subdirs;
    std::filesystem::directory_iterator it(dir, std::filesystem::directory_options::skip_permission_denied, ec);
    for (; !ec && it != std::filesystem::directory_iterator(); it.increment(ec)) {
        std::error_code entry_ec;
        if (!it->is_directory(entry_ec) || entry_ec) {
            continue;
        }
        const std::string name = path_to_utf8(it->path().filename());
        if (ignored_dir(name) || name == ".git") {
            continue;
        }
        subdirs.push_back(it->path());
    }
    std::sort(subdirs.begin(), subdirs.end());
    for (const auto& sub : subdirs) {
        scan_recursive(sub, depth + 1, out);
    }
}

std::filesystem::path find_csproj_near(const std::filesystem::path& root)
{
    std::vector<Candidate> found;
    scan_recursive(root, 0, found);
    std::sort(found.begin(), found.end(), [](const Candidate& a, const Candidate& b) {
        if (a.depth != b.depth) return a.depth < b.depth;
        if (a.marker.priority != b.marker.priority) return a.marker.priority < b.marker.priority;
        return a.file < b.file;
    });
    for (const Candidate& candidate : found) {
        if (candidate.marker.kind == "dotnet") {
            return candidate.file;
        }
    }
    return {};
}

std::filesystem::path find_entry_file(const std::filesystem::path& root)
{
    for (const char* name : { "main.py", "app.py", "run.py" }) {
        std::filesystem::path candidate = root / name;
        std::error_code ec;
        if (std::filesystem::exists(candidate, ec)) {
            return candidate;
        }
    }
    return {};
}

ProjectInfo build_info(const Candidate& candidate, const std::filesystem::path& workspace)
{
    ProjectInfo info;
    info.found = true;
    info.file = candidate.file;
    info.root = candidate.root;
    info.kind = candidate.marker.kind;
    info.badge = candidate.marker.badge;
    info.name = path_to_utf8(candidate.file.filename());

    const std::string file = quote_arg(candidate.file);
    const std::string root = quote_arg(candidate.root);

    if (info.kind == "dotnet-solution") {
        info.build_command = "dotnet build " + file;
        std::filesystem::path csproj = find_csproj_near(candidate.root);
        if (csproj.empty() && !workspace.empty()) {
            csproj = find_csproj_near(workspace);
        }
        if (!csproj.empty()) {
            info.run_command = "dotnet run --project " + quote_arg(csproj);
        }
    } else if (info.kind == "dotnet") {
        info.build_command = "dotnet build " + file;
        info.run_command = "dotnet run --project " + file;
    } else if (info.kind == "msbuild") {
        info.build_command = "msbuild " + file + " /p:Configuration=Debug";
    } else if (info.kind == "cmake") {
        const std::string build_dir = quote_arg(candidate.root / "build");
        info.build_command = "cmake -S " + root + " -B " + build_dir + " && cmake --build " + build_dir;
    } else if (info.kind == "cargo") {
        info.build_command = "cargo build";
        info.run_command = "cargo run";
    } else if (info.kind == "go") {
        info.build_command = "go build ./...";
        info.run_command = "go run .";
    } else if (info.kind == "node") {
        info.build_command = "npm run build";
        info.run_command = "npm start";
    } else if (info.kind == "deno") {
        info.build_command = "deno check .";
        info.run_command = "deno task start";
    } else if (info.kind == "python") {
        info.build_command = "python -m compileall -q " + root;
        std::filesystem::path entry = find_entry_file(candidate.root);
        if (!entry.empty()) {
            info.run_command = "python " + quote_arg(entry);
        }
    } else if (info.kind == "make") {
        info.build_command = "make";
    } else if (info.kind == "maven") {
        info.build_command = "mvn package";
        info.run_command = "mvn exec:java";
    } else if (info.kind == "gradle") {
        info.build_command = "gradle build";
        info.run_command = "gradle run";
    } else if (info.kind == "swift") {
        info.build_command = "swift build";
        info.run_command = "swift run";
    } else if (info.kind == "dart") {
        info.build_command = "dart pub get";
        info.run_command = "dart run";
    } else if (info.kind == "php") {
        info.build_command = "composer install";
    } else if (info.kind == "ruby") {
        info.build_command = "bundle install";
    } else if (info.kind == "elixir") {
        info.build_command = "mix compile";
        info.run_command = "mix run";
    } else if (info.kind == "haskell") {
        info.build_command = "stack build";
        info.run_command = "stack run";
    } else if (info.kind == "xcode") {
        info.build_command = "xcodebuild";
    }
    return info;
}

std::optional<Candidate> choose_candidate(const std::vector<Candidate>& candidates)
{
    if (candidates.empty()) {
        return std::nullopt;
    }
    std::vector<Candidate> sorted = candidates;
    std::sort(sorted.begin(), sorted.end(), [](const Candidate& a, const Candidate& b) {
        if (a.depth != b.depth) return a.depth < b.depth;
        if (a.marker.priority != b.marker.priority) return a.marker.priority < b.marker.priority;
        return a.file < b.file;
    });
    return sorted.front();
}

std::optional<Candidate> upward_candidate(const std::filesystem::path& current_file, const std::filesystem::path& workspace)
{
    if (current_file.empty()) {
        return std::nullopt;
    }
    std::error_code ec;
    std::filesystem::path dir = current_file.parent_path();
    if (dir.empty() || !std::filesystem::is_directory(dir, ec)) {
        return std::nullopt;
    }
    const bool use_boundary = !workspace.empty() && is_within(dir, workspace);
    std::filesystem::path boundary = use_boundary ? workspace : dir.root_path();
    for (int level = 0; level < 24 && !dir.empty(); ++level) {
        std::vector<Candidate> found;
        scan_directory_markers(dir, 0, found);
        if (auto best = choose_candidate(found)) {
            return best;
        }
        if (use_boundary && normalize_key(dir) == normalize_key(boundary)) {
            break;
        }
        std::filesystem::path parent = dir.parent_path();
        if (parent.empty() || parent == dir) {
            break;
        }
        dir = parent;
    }
    return std::nullopt;
}

}

ProjectInfo find_project(const std::filesystem::path& workspace, const std::filesystem::path& current_file)
{
    std::optional<Candidate> file_candidate;
    const bool file_in_workspace = !current_file.empty() && !workspace.empty() && is_within(current_file, workspace);
    if (!current_file.empty() && (file_in_workspace || workspace.empty())) {
        file_candidate = upward_candidate(current_file, workspace);
    }

    std::optional<Candidate> workspace_candidate;
    if (!workspace.empty()) {
        std::error_code ec;
        if (std::filesystem::is_directory(workspace, ec)) {
            std::vector<Candidate> found;
            scan_recursive(workspace, 0, found);
            workspace_candidate = choose_candidate(found);
        }
    }

    if (file_candidate.has_value() && file_in_workspace) {
        return build_info(*file_candidate, workspace);
    }
    if (workspace_candidate.has_value()) {
        return build_info(*workspace_candidate, workspace);
    }
    if (!file_candidate.has_value() && !current_file.empty()) {
        file_candidate = upward_candidate(current_file, workspace);
    }
    if (file_candidate.has_value()) {
        return build_info(*file_candidate, workspace);
    }
    return ProjectInfo();
}
