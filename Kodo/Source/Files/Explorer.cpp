// Licensed under GPL-v3.0

#include "Files/Explorer.h"

#include <algorithm>
#include <cctype>
#include <iterator>
#include <memory>
#include <set>
#include <string>
#include <vector>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#endif

#include "Files/FileIcons.h"
#include "Infrastructure/Paths.h"

namespace {

struct TreeNode {
    std::filesystem::path path;
    std::string name;
    bool directory = false;
    bool expanded = false;
    bool loaded = false;
    std::vector<std::unique_ptr<TreeNode>> children;
};

std::filesystem::path g_root;
std::unique_ptr<TreeNode> g_tree;

std::string lower_text(const std::string& text)
{
    std::string out = text;
    for (char& c : out) {
        c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    }
    return out;
}

std::string path_key(const std::filesystem::path& path)
{
    return lower_text(path_to_utf8(path.lexically_normal()));
}

bool natural_less(const std::string& a, const std::string& b)
{
    size_t i = 0;
    size_t j = 0;
    while (i < a.size() && j < b.size()) {
        const unsigned char ca = static_cast<unsigned char>(a[i]);
        const unsigned char cb = static_cast<unsigned char>(b[j]);
        if (std::isdigit(ca) && std::isdigit(cb)) {
            size_t ai = i;
            size_t aj = j;
            while (i < a.size() && a[i] == '0') ++i;
            while (j < b.size() && b[j] == '0') ++j;
            size_t ei = i;
            size_t ej = j;
            while (ei < a.size() && std::isdigit(static_cast<unsigned char>(a[ei]))) ++ei;
            while (ej < b.size() && std::isdigit(static_cast<unsigned char>(b[ej]))) ++ej;
            if (ei - i != ej - j) return ei - i < ej - j;
            for (size_t k = 0; k < ei - i; ++k) {
                if (a[i + k] != b[j + k]) return a[i + k] < b[j + k];
            }
            if (ai != i || aj != j) return ai == i;
            i = ei;
            j = ej;
            continue;
        }
        const unsigned char la = static_cast<unsigned char>(std::tolower(ca));
        const unsigned char lb = static_cast<unsigned char>(std::tolower(cb));
        if (la != lb) return la < lb;
        ++i;
        ++j;
    }
    return a.size() < b.size();
}

bool is_hidden_entry(const std::filesystem::path& path, const std::string& name)
{
    if (name == ".git") {
        return true;
    }
#ifdef _WIN32
    DWORD attrs = GetFileAttributesW(path.wstring().c_str());
    if (attrs != INVALID_FILE_ATTRIBUTES && (attrs & (FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM))) {
        return true;
    }
#else
    (void)path;
#endif
    return false;
}

std::vector<std::unique_ptr<TreeNode>> load_children(const std::filesystem::path& dir, const std::set<std::string>& expanded, int depth)
{
    std::vector<std::unique_ptr<TreeNode>> dirs;
    std::vector<std::unique_ptr<TreeNode>> files;
    std::error_code ec;
    std::filesystem::directory_iterator it(dir, std::filesystem::directory_options::skip_permission_denied, ec);
    for (; !ec && it != std::filesystem::directory_iterator(); it.increment(ec)) {
        const std::filesystem::directory_entry& entry = *it;
        std::error_code entry_ec;
        const std::string name = path_to_utf8(entry.path().filename());
        if (name.empty() || is_hidden_entry(entry.path(), name)) {
            continue;
        }
        const bool is_dir = entry.is_directory(entry_ec);
        if (entry_ec) {
            continue;
        }
        auto node = std::make_unique<TreeNode>();
        node->path = entry.path();
        node->name = name;
        node->directory = is_dir;
        if (is_dir && depth < 32) {
            node->expanded = expanded.find(path_key(node->path)) != expanded.end();
            if (node->expanded) {
                node->children = load_children(node->path, expanded, depth + 1);
                node->loaded = true;
            }
        }
        if (is_dir) {
            dirs.push_back(std::move(node));
        } else {
            files.push_back(std::move(node));
        }
    }

    auto sorter = [](const std::unique_ptr<TreeNode>& left, const std::unique_ptr<TreeNode>& right) {
        return natural_less(left->name, right->name);
    };
    std::sort(dirs.begin(), dirs.end(), sorter);
    std::sort(files.begin(), files.end(), sorter);
    dirs.insert(dirs.end(), std::make_move_iterator(files.begin()), std::make_move_iterator(files.end()));
    return dirs;
}

void collect_expanded(const TreeNode& node, std::set<std::string>& expanded)
{
    if (node.directory && node.expanded) {
        expanded.insert(path_key(node.path));
        for (const auto& child : node.children) {
            collect_expanded(*child, expanded);
        }
    }
}

void append_rows(const TreeNode& node, int depth, std::vector<ExplorerEntry>& rows)
{
    for (const auto& child_ptr : node.children) {
        const TreeNode& child = *child_ptr;
        ExplorerEntry row;
        row.name = child.name;
        row.depth = depth;
        row.is_directory = child.directory;
        row.expanded = child.expanded;
        row.path = child.path;
        FileIcon icon = file_icon_for(child.path, child.directory, child.expanded);
        row.icon = icon.text;
        row.color = icon.rgb;
        rows.push_back(row);
        if (child.directory && child.expanded) {
            append_rows(child, depth + 1, rows);
        }
    }
}

void collect_nodes(TreeNode& node, std::vector<TreeNode*>& nodes)
{
    for (const auto& child : node.children) {
        nodes.push_back(child.get());
        if (child->directory && child->expanded) {
            collect_nodes(*child, nodes);
        }
    }
}

}

std::filesystem::path explorer_root()
{
    return g_root;
}

bool explorer_has_root()
{
    return !g_root.empty();
}

void explorer_open_root(const std::filesystem::path& root)
{
    std::error_code ec;
    if (root.empty() || !std::filesystem::is_directory(root, ec)) {
        g_root.clear();
        g_tree.reset();
        return;
    }
    std::filesystem::path absolute_root = std::filesystem::absolute(root, ec);
    if (ec) {
        absolute_root = root;
    }
    absolute_root = absolute_root.lexically_normal();
    g_root = absolute_root;
    g_tree = std::make_unique<TreeNode>();
    g_tree->path = absolute_root;
    g_tree->name = path_to_utf8(absolute_root.filename().empty() ? absolute_root : absolute_root.filename());
    g_tree->directory = true;
    g_tree->expanded = true;
    std::set<std::string> expanded;
    g_tree->children = load_children(absolute_root, expanded, 0);
    g_tree->loaded = true;
}

void explorer_close_root()
{
    g_root.clear();
    g_tree.reset();
}

void explorer_refresh()
{
    if (g_root.empty() || !g_tree) {
        return;
    }
    std::set<std::string> expanded;
    collect_expanded(*g_tree, expanded);
    g_tree->children = load_children(g_root, expanded, 0);
    g_tree->loaded = true;
}

std::vector<ExplorerEntry> explorer_entries()
{
    std::vector<ExplorerEntry> rows;
    if (!g_tree) {
        return rows;
    }
    append_rows(*g_tree, 0, rows);
    return rows;
}

bool explorer_toggle_at(size_t index)
{
    if (!g_tree) {
        return false;
    }
    std::vector<TreeNode*> nodes;
    collect_nodes(*g_tree, nodes);
    if (index >= nodes.size()) {
        return false;
    }
    TreeNode* node = nodes[index];
    if (!node->directory) {
        return false;
    }
    if (node->expanded) {
        node->expanded = false;
        explorer_refresh();
        return true;
    }
    node->expanded = true;
    std::set<std::string> expanded;
    collect_expanded(*g_tree, expanded);
    if (!node->loaded) {
        node->children = load_children(node->path, expanded, 0);
        node->loaded = true;
    }
    return true;
}

bool explorer_expand_path(const std::filesystem::path& dir)
{
    if (!g_tree || g_root.empty() || dir.empty()) {
        return false;
    }
    std::error_code ec;
    const std::filesystem::path root = g_root.lexically_normal();
    std::filesystem::path target = std::filesystem::absolute(dir, ec).lexically_normal();
    if (ec) {
        target = dir.lexically_normal();
    }
    if (path_key(target) == path_key(root)) {
        std::set<std::string> expanded;
        collect_expanded(*g_tree, expanded);
        g_tree->children = load_children(root, expanded, 0);
        g_tree->loaded = true;
        return true;
    }
    const std::filesystem::path relative = target.lexically_relative(root);
    if (relative.empty()) {
        return false;
    }
    for (const auto& part : relative) {
        if (part == "..") {
            return false;
        }
    }
    std::set<std::string> expanded;
    collect_expanded(*g_tree, expanded);
    std::filesystem::path current = root;
    for (const auto& part : relative) {
        if (part == ".") {
            continue;
        }
        current /= part;
        expanded.insert(path_key(current));
    }
    g_tree->children = load_children(g_root, expanded, 0);
    g_tree->loaded = true;
    return true;
}

void explorer_collapse_all()
{
    if (!g_tree) {
        return;
    }
    std::vector<TreeNode*> nodes;
    collect_nodes(*g_tree, nodes);
    for (TreeNode* node : nodes) {
        node->expanded = false;
    }
    explorer_refresh();
}
