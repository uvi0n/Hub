import AppKit
import SwiftUI

enum Delivery {
    case preview(String, String), extensionZip(String, String), unavailable
}
struct Product: Identifiable {
    let name, purpose, symbol: String
    let tint: Color
    let delivery: Delivery
    var id: String { name }
    var releasePage: URL { URL(string: "https://github.com/uvi0n/\(name)/releases")! }
    var download: URL? {
        let tag: String, file: String
        switch delivery {
        case let .preview(t, f), let .extensionZip(t, f): tag = t; file = f
        case .unavailable: return nil
        }
        let base = releasePage.appendingPathComponent("download").appendingPathComponent(tag)
        return base.appendingPathComponent(file)
    }
    var status: String {
        switch delivery {
        case .preview: return "ПРЕДВАРИТЕЛЬНАЯ ВЕРСИЯ"
        case .extensionZip: return "РАСШИРЕНИЕ"
        case .unavailable: return "НЕТ СБОРКИ ДЛЯ MAC"
        }
    }
    var detail: String {
        switch name {
        case "Slot": return "Mac 0.1.0 preview · часы, календарь и заметки"
        case "Sync": return "Android по USB · для iPhone открывает QuickTime или настройки AirPlay"
        case "Link": return "Просмотр экрана Windows с согласия · без управления и без хоста на Mac"
        case "View": return "Chrome и Edge · установка из распакованной папки"
        default: return "Публичной сборки для macOS пока нет"
        }
    }
    var action: String {
        switch delivery {
        case .preview: return "Скачать для Mac"
        case .extensionZip: return "Скачать ZIP"
        case .unavailable: return "Релизы на GitHub"
        }
    }
    static let all: [Product] = [
        .init(name: "Slot", purpose: "Виджеты и рабочий стол", symbol: "square.grid.2x2", tint: Color(hex: 0xA2B6FF), delivery: .preview("v1.3.35", "Slot-macOS-0.1.0-preview.zip")),
        .init(name: "Sync", purpose: "Экран телефона на компьютере", symbol: "iphone", tint: Color(hex: 0x90DCCA), delivery: .preview("macos-v0.1.0-preview", "Sync-macOS-Universal.zip")),
        .init(name: "Link", purpose: "Удалённая помощь и управление", symbol: "display.2", tint: Color(hex: 0x8DD8F9), delivery: .preview("macos-v0.1.0-preview", "Link-macOS-universal-preview.zip")),
        .init(name: "View", purpose: "Видео поверх других окон", symbol: "pip", tint: Color(hex: 0xC1ADF7), delivery: .extensionZip("v0.1.3", "View-Chrome-Edge.zip")),
        .init(name: "Blink", purpose: "Быстрая передача файлов", symbol: "paperplane", tint: Color(hex: 0xFFD497), delivery: .unavailable),
    ]
}
private extension Color {
    init(hex: UInt32) {
        self.init(red: Double((hex >> 16) & 255) / 255, green: Double((hex >> 8) & 255) / 255, blue: Double(hex & 255) / 255)
    }
}
@main struct HubApp: App {
    var body: some Scene {
        WindowGroup {
            Dashboard()
                .frame(minWidth: 760, minHeight: 610)
                .preferredColorScheme(.dark)
                .onAppear { Smoke.runIfRequested() }
        }
        .defaultSize(width: 880, height: 680)
    }
}
private struct Dashboard: View {
    @Environment(\.openURL) private var openURL
    @State private var query = ""
    @State private var showGuide = false
    @FocusState private var searchFocus: Bool
    var matches: [Product] {
        let clean = query.trimmingCharacters(in: .whitespacesAndNewlines)
        return clean.isEmpty ? Product.all : Product.all.filter { ($0.name + " " + $0.purpose + " " + $0.detail).localizedCaseInsensitiveContains(clean) }
    }
    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            HStack(spacing: 13) {
                Image(systemName: "square.grid.2x2")
                    .font(.system(size: 23, weight: .semibold)).foregroundStyle(Color(hex: 0xAEBCFF))
                    .frame(width: 48, height: 48).background(Color(hex: 0x222A46), in: RoundedRectangle(cornerRadius: 13))
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 3) {
                    Text("Hub").font(.system(size: 31, weight: .semibold, design: .rounded))
                    Text("Все инструменты в одном месте").font(.subheadline).foregroundStyle(.secondary)
                }
                Spacer()
                Label {
                    TextField("Найти приложение", text: $query).textFieldStyle(.plain)
                        .focused($searchFocus).accessibilityIdentifier("hub-search")
                } icon: { Image(systemName: "magnifyingglass").foregroundStyle(.secondary) }
                .padding(9).frame(width: 205)
                .background(Color(hex: 0x181B25), in: RoundedRectangle(cornerRadius: 9))
                Button("Поиск") { searchFocus = true }.keyboardShortcut("f", modifiers: .command)
                    .frame(width: 0, height: 0).opacity(0).accessibilityHidden(true)
            }
            if matches.isEmpty {
                VStack(spacing: 9) {
                    Image(systemName: "magnifyingglass").font(.title2)
                    Text("Ничего не найдено").font(.headline)
                    Button("Очистить поиск") { query = "" }
                }.frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                ScrollView {
                    VStack(spacing: 9) {
                        ForEach(matches) { entry in row(entry) }
                    }.frame(maxWidth: .infinity).padding(.bottom, 2)
                }
            }
            HStack {
                Text("macOS Preview  •  v0.1.0").font(.caption).foregroundStyle(.secondary)
                Spacer()
                Link("Релизы Hub", destination: URL(string: "https://github.com/uvi0n/Hub/releases")!).font(.caption)
            }
        }
        .padding(25)
        .background(Color(hex: 0x10121A))
        .sheet(isPresented: $showGuide) { guide }
    }
    private func row(_ product: Product) -> some View {
        HStack(spacing: 13) {
            Image(systemName: product.symbol).font(.system(size: 18, weight: .medium))
                .foregroundStyle(product.tint).frame(width: 44, height: 44)
                .background(product.tint.opacity(0.13), in: RoundedRectangle(cornerRadius: 11)).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 8) {
                    Text(product.name).font(.system(size: 16, weight: .semibold))
                    Text(product.status).font(.system(size: 8, weight: .semibold)).tracking(0.45)
                        .foregroundStyle(product.download == nil ? Color.secondary : product.tint)
                }
                Text(product.purpose).font(.system(size: 12, weight: .medium))
                Text(product.detail).font(.system(size: 11)).foregroundStyle(.secondary)
            }
            Spacer(minLength: 10)
            if let url = product.download {
                if product.name == "View" {
                    Button("Как установить") { showGuide = true }
                        .buttonStyle(.borderless)
                }
                Button { openURL(product.releasePage) } label: { Image(systemName: "arrow.up.right") }
                    .buttonStyle(.borderless).help("Релизы " + product.name)
                    .accessibilityLabel("Релизы " + product.name)
                Button(product.action) { openURL(url) }
                    .buttonStyle(.borderedProminent).tint(product.tint.opacity(0.34))
                    .accessibilityLabel(product.action + ": " + product.name)
            } else {
                Button(product.action) { openURL(product.releasePage) }.buttonStyle(.bordered)
            }
        }
        .padding(.horizontal, 13).padding(.vertical, 11)
        .background(Color(hex: 0x1A1D29), in: RoundedRectangle(cornerRadius: 12))
        .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(.white.opacity(0.055)))
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("hub-card-" + product.name.lowercased())
    }
    private var guide: some View {
        VStack(alignment: .leading, spacing: 13) {
            Text("Установить View").font(.title2.bold())
            Text("1. Скачай ZIP и распакуй его.")
            Text("2. В Chrome открой chrome://extensions, в Edge — edge://extensions.")
            Text("3. Включи режим разработчика и выбери «Загрузить распакованное расширение».")
            Text("4. Укажи распакованную папку, в которой лежит manifest.json.")
            Text("Для обновления скачай новый ZIP со страницы релизов. Hub не меняет настройки браузера.").foregroundStyle(.secondary)
            HStack {
                Button("Скопировать адрес Chrome") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString("chrome://extensions", forType: .string)
                }
                Spacer()
                Button("Готово") { showGuide = false }.keyboardShortcut(.defaultAction)
            }
        }.padding(24).frame(width: 470)
    }
}
enum Smoke {
    static func runIfRequested() {
        let arguments = CommandLine.arguments
        guard let i = arguments.firstIndex(of: "--smoke-report"), i + 1 < arguments.count else { return }
        let products = Product.all
        let configOk = products.map(\.name) == ["Slot", "Sync", "Link", "View", "Blink"]
            && products.filter { $0.download != nil }.map(\.name) == ["Slot", "Sync", "Link", "View"]
            && products.compactMap(\.download).allSatisfy { $0.scheme == "https" && $0.host == "github.com" && $0.pathExtension == "zip" && !$0.path.contains("v1.3.36") }
            && products.first?.download?.lastPathComponent == "Slot-macOS-0.1.0-preview.zip"
            && products.first(where: { $0.name == "Sync" })?.download?.absoluteString == "https://github.com/uvi0n/Sync/releases/download/macos-v0.1.0-preview/Sync-macOS-Universal.zip"
            && products.first(where: { $0.name == "Link" })?.download?.absoluteString == "https://github.com/uvi0n/Link/releases/download/macos-v0.1.0-preview/Link-macOS-universal-preview.zip"
            && products.first(where: { $0.name == "View" })?.download?.lastPathComponent == "View-Chrome-Edge.zip"
        let report = configOk ? "PASS: app window and five-product macOS catalog" : "FAIL: invalid macOS catalog"
        let output = URL(fileURLWithPath: arguments[i + 1])
        do { try report.write(to: output, atomically: true, encoding: .utf8) }
        catch { NSLog("Hub smoke report could not be written: %@", error.localizedDescription) }
        DispatchQueue.main.async { NSApp.terminate(nil) }
    }
}
