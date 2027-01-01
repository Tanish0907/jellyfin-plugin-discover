import java.util.Properties

plugins { id("com.android.application"); id("org.jetbrains.kotlin.android") }

// The signing key stays out of the repository. TV_SIGNING names a properties file with store, password and alias.
val signing = System.getenv("TV_SIGNING")?.let { f -> Properties().apply { file(f).inputStream().use { load(it) } } }

android {
    namespace = "com.classicred.tv"
    compileSdk = 36
    defaultConfig { applicationId = "com.classicred.tv"; minSdk = 23; targetSdk = 35; versionCode = 2; versionName = "1.0.1" }
    signingConfigs {
        if (signing != null) create("own") {
            storeFile = file(signing.getProperty("store")); storePassword = signing.getProperty("password")
            keyAlias = signing.getProperty("alias"); keyPassword = signing.getProperty("password")
        }
    }
    // Test builds install beside the real app.
    buildTypes { debug { applicationIdSuffix = ".test" }; release {
        isMinifyEnabled = true; isShrinkResources = true
        proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"))
        signingConfig = signingConfigs.findByName("own") ?: signingConfigs.getByName("debug")
    } }
    buildFeatures { buildConfig = true }
    compileOptions { sourceCompatibility = JavaVersion.VERSION_17; targetCompatibility = JavaVersion.VERSION_17 }
}
kotlin { compilerOptions { jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17) } }

dependencies {
    implementation("androidx.leanback:leanback:1.0.0")
    implementation("androidx.recyclerview:recyclerview:1.4.0")
    implementation("androidx.activity:activity-ktx:1.10.1")
    implementation("io.coil-kt:coil:2.7.0")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.10.2")
    for (m in listOf("exoplayer", "exoplayer-hls", "ui")) implementation("androidx.media3:media3-$m:1.11.2")
}
