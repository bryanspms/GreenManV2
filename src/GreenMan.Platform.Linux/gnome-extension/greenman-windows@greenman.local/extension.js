import Gio from 'gi://Gio';
import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';

const xml = `<node>
  <interface name="org.greenman.Windows">
    <method name="ListWindows"><arg type="s" direction="out"/></method>
    <method name="FocusWindow"><arg type="s" direction="in"/><arg type="b" direction="out"/></method>
    <method name="MoveWindow">
      <arg type="s" direction="in"/><arg type="i" direction="in"/><arg type="i" direction="in"/>
      <arg type="i" direction="in"/><arg type="i" direction="in"/><arg type="b" direction="out"/>
    </method>
    <method name="CloseWindow"><arg type="s" direction="in"/><arg type="b" direction="out"/></method>
  </interface>
</node>`;

export default class GreenManWindowBridge extends Extension {
    enable() {
        this._dbus = Gio.DBusExportedObject.wrapJSObject(xml, this);
        this._dbus.export(Gio.DBus.session, '/org/greenman/Windows');
        this._owner = Gio.bus_own_name_on_connection(
            Gio.DBus.session, 'org.greenman.Windows', Gio.BusNameOwnerFlags.NONE, null, null);
    }

    disable() {
        Gio.bus_unown_name(this._owner);
        this._dbus.unexport();
        this._dbus = null;
    }

    _windows() {
        return global.get_window_actors().map(actor => actor.meta_window).filter(window => window);
    }

    _find(id) {
        return this._windows().find(window => String(window.get_stable_sequence()) === id);
    }

    ListWindows() {
        const focused = global.display.focus_window;
        return JSON.stringify(this._windows().map(window => ({
            id: String(window.get_stable_sequence()),
            title: window.get_title() ?? '',
            appName: window.get_wm_class() ?? '',
            isFocused: window === focused,
            processId: window.get_pid() || null,
        })));
    }

    FocusWindow(id) {
        const window = this._find(id);
        if (!window) return false;
        window.activate(global.get_current_time());
        return true;
    }

    MoveWindow(id, x, y, width, height) {
        const window = this._find(id);
        if (!window || width <= 0 || height <= 0) return false;
        window.move_resize_frame(true, x, y, width, height);
        return true;
    }

    CloseWindow(id) {
        const window = this._find(id);
        if (!window) return false;
        window.delete(global.get_current_time());
        return true;
    }
}
