import { ModRegistrar } from "cs2/modding";
import { AutoMailBoxesMenuButton, AutoMailBoxesPanel } from "./mods/AutoMailBoxesMenu";

const register: ModRegistrar = (moduleRegistry) => {
    moduleRegistry.append("UniversalModMenu", AutoMailBoxesMenuButton);
    moduleRegistry.append("Game", AutoMailBoxesPanel);
};

export default register;
