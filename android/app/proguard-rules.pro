# EasyLocalDrop: keep reflection-heavy ML Kit entry points; AndroidX libraries ship their own rules.
-keep class com.google.mlkit.** { *; }
-keep class com.google.android.odml.** { *; }
-keep class com.google.android.gms.internal.mlkit_vision_barcode.** { *; }
-dontwarn com.google.common.**
