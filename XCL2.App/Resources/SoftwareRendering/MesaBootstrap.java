package xcl.render;

/** Load the selected WGL implementation before GLFW asks Windows for opengl32.dll by name. */
public final class MesaBootstrap {
    private MesaBootstrap() {}

    public static void premain(String ignored) {
        System.load(System.getProperty("org.lwjgl.opengl.libname"));
    }
}
