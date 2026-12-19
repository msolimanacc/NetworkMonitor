import 'package:material_ui/material_ui.dart';

/// Lightweight dark NOC theme tuned for clarity and low GPU/CPU overhead.
///
/// Avoids blur/backdrop filters and keeps elevation flat so older Android 7+
/// and iOS 13+ devices render smoothly at 60 FPS.
class NocTheme {
  NocTheme._();

  static const Color background = Color(0xFF0B1120);
  static const Color surface = Color(0xFF111827);
  static const Color surfaceElevated = Color(0xFF1E293B);
  static const Color border = Color(0xFF283548);
  static const Color accent = Color(0xFF06B6D4);
  static const Color allow = Color(0xFF10B981);
  static const Color deny = Color(0xFFF43F5E);
  static const Color warn = Color(0xFFF59E0B);
  static const Color textMuted = Color(0xFF94A3B8);

  static ThemeData dark() {
    const scheme = ColorScheme.dark(
      primary: accent,
      onPrimary: Color(0xFF042F39),
      secondary: allow,
      onSecondary: Color(0xFF04271B),
      error: deny,
      surface: surface,
      onSurface: Color(0xFFF1F5F9),
    );

    return ThemeData(
      useMaterial3: true,
      brightness: Brightness.dark,
      colorScheme: scheme,
      scaffoldBackgroundColor: background,
      appBarTheme: const AppBarTheme(
        backgroundColor: surface,
        foregroundColor: Color(0xFFF1F5F9),
        elevation: 0,
        surfaceTintColor: Colors.transparent,
        centerTitle: false,
      ),
      cardTheme: CardThemeData(
        color: surface,
        elevation: 0,
        margin: EdgeInsets.zero,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(12),
          side: const BorderSide(color: border),
        ),
      ),
      inputDecorationTheme: InputDecorationTheme(
        filled: true,
        fillColor: surfaceElevated,
        isDense: true,
        border: OutlineInputBorder(
          borderRadius: BorderRadius.circular(10),
          borderSide: const BorderSide(color: border),
        ),
        enabledBorder: OutlineInputBorder(
          borderRadius: BorderRadius.circular(10),
          borderSide: const BorderSide(color: border),
        ),
        focusedBorder: OutlineInputBorder(
          borderRadius: BorderRadius.circular(10),
          borderSide: const BorderSide(color: accent, width: 1.5),
        ),
      ),
      bottomNavigationBarTheme: const BottomNavigationBarThemeData(
        backgroundColor: surface,
        selectedItemColor: accent,
        unselectedItemColor: textMuted,
        type: BottomNavigationBarType.fixed,
        elevation: 0,
      ),
      navigationRailTheme: const NavigationRailThemeData(
        backgroundColor: surface,
        selectedIconTheme: IconThemeData(color: accent),
        selectedLabelTextStyle: TextStyle(
          color: accent,
          fontWeight: FontWeight.w600,
        ),
        unselectedIconTheme: IconThemeData(color: textMuted),
        unselectedLabelTextStyle: TextStyle(color: textMuted),
      ),
      dividerTheme: const DividerThemeData(
        color: border,
        thickness: 1,
        space: 1,
      ),
    );
  }
}
