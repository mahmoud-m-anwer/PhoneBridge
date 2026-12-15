plugins {
    id("com.android.application") version "8.5.2" apply false
    id("org.jetbrains.kotlin.android") version "1.9.24" apply false
}

// Route intermediate native AAPT2 / DEX build outputs to an ASCII cache folder so builds succeed even in Unicode/Arabic workspaces
allprojects {
    val localAppData = System.getenv("LOCALAPPDATA") ?: System.getProperty("java.io.tmpdir")
    layout.buildDirectory.set(file("$localAppData/NexLinkAndroidBuild/${project.name}"))
}
