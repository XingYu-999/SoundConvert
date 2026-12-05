package com.example.soundconvertclient.ui.theme

import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

private val BridgeColors=lightColorScheme(primary=Color(0xFF0958D9),onPrimary=Color.White,primaryContainer=Color(0xFFE8F1FF),onPrimaryContainer=Color(0xFF0958D9),background=Color(0xFFF4F7FB),surface=Color.White,onSurface=Color(0xFF172033),onBackground=Color(0xFF172033),onSurfaceVariant=Color(0xFF667085),outlineVariant=Color(0xFFDFE6EF),error=Color(0xFFBE123C))
@Composable fun SoundConvertClientTheme(content: @Composable ()->Unit) { MaterialTheme(colorScheme=BridgeColors,typography=Typography(),content=content) }
