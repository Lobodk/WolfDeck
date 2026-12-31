buildscript {
    repositories {
        mavenCentral()
    }
    dependencies {
        classpath("org.jetbrains.kotlin:kotlin-gradle-plugin:2.3.20")
    }
}

plugins {
    id("com.android.application") version "9.3.1"
    id("org.jetbrains.kotlin.plugin.compose") version "2.3.20"
}

android {
    sourceSets.getByName("main").assets.srcDir("../../assets/icons")
    namespace = "com.wolfdeck.app"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.wolfdeck.app"
        minSdk = 29
        targetSdk = 36
        versionCode = 1205
        versionName = "0.12.4b"
        testInstrumentationRunner = "com.wolfdeck.app.UpdateTrustCheck"
        val roots = providers.fileContents(rootProject.layout.projectDirectory.file("../windows/updates/UpdateRoot.props")).asText.get()
        val updateKey = requireNotNull(Regex("<WolfDeckUpdatePublicKey>([^<]+)</WolfDeckUpdatePublicKey>").find(roots)).groupValues[1]
        resValue("string", "android_update_root", updateKey)
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures {
        compose = true
        resValues = true
    }

    buildTypes {
        getByName("release") {
            vcsInfo.include = false
        }
    }
}

dependencies {
    implementation(project(":transport"))
    implementation(platform("androidx.compose:compose-bom:2025.10.01"))
    implementation("androidx.activity:activity-compose:1.11.0")
    implementation("androidx.compose.material3:material3")
    implementation("org.bouncycastle:bcprov-jdk18on:1.87")
}
