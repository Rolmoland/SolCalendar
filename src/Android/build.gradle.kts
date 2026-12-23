plugins {
    id("com.android.application") version "8.8.2"
    id("org.jetbrains.kotlin.android") version "2.1.20"
}

android {
    namespace = "local.calendar.today"
    compileSdk = 35
    defaultConfig {
        applicationId = namespace
        minSdk = 26
        targetSdk = 35
        versionCode = 1
        versionName = "0.2"
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}
kotlin { jvmToolchain(17) }
