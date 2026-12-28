"""Prints the tasks of an ok-script project and their settings, as its own window shows them, as one line of JSON.

OK-Manager runs this with the project's own Python in the project's folder:
    python okscript_settings.py <config module> <locale>
It only creates the task objects. No window, device or game is looked for, and nothing is saved.
"""
import gettext
import importlib
import inspect
import json
import os
import sys


class Stand:
    """Stands in for the running program, which some tasks ask things while they are created."""

    scene = None

    def __getattr__(self, name):
        if name.startswith('__'):
            raise AttributeError(name)
        return Stand()

    def __call__(self, *args, **kwargs):
        return Stand()

    def __getitem__(self, key):
        return Stand()

    def __iter__(self):
        return iter(())

    def __len__(self):
        return 0

    def __bool__(self):
        return False


class Locale(str):
    def name(self):
        return str(self)


class App(Stand):
    def __init__(self, config, locale):
        self.config = config
        self.locale = Locale(locale)
        self.texts = gettext.translation('ok', 'i18n', languages=[locale, locale.split('_')[0]], fallback=True)

    def tr(self, text):
        return self.texts.gettext(text) if text and isinstance(text, str) else text


def kind_of(spec, default):
    """The rules by which ok-script picks an editor for a setting; None when a phone cannot offer it."""
    spec = spec if isinstance(spec, dict) else {}
    kind = spec.get('type')
    if not kind:
        if 'buttons' in spec or 'callback' in spec:
            return None
        if 'options' in spec:
            kind = 'multi_selection' if isinstance(default, list) else 'drop_down'
    if kind == 'drop_down':
        return 'list' if isinstance(default, list) and 'options_available' in spec else 'choice'
    if kind:
        return {'multi_selection': 'choices', 'text_edit': 'lines', 'line_edit': 'text'}.get(kind)
    if isinstance(default, bool):
        return 'switch'
    if isinstance(default, int):
        return 'whole'
    if isinstance(default, float):
        return 'number'
    if isinstance(default, list):
        return 'list'
    if isinstance(default, str):
        return 'lines' if len(default) > 16 or '\n' in default else 'text'
    return None


def as_list(keys):
    return [] if keys is None else [keys] if isinstance(keys, str) else list(keys)


def settings_of(config, defaults, descriptions, types, app):
    types, descriptions = types or {}, descriptions or {}
    title = str(app.config.get('gui_title', ''))

    def label(text):
        return str(app.tr(str(text))).replace('{app_name}', title)

    # A setting under another one only shows while that one has a certain value.
    conditions = {}
    for parent, spec in types.items():
        rules = spec.get('sub_configs') if isinstance(spec, dict) else None
        if not isinstance(rules, dict):
            continue
        for value, keys in rules.items():
            for key in as_list(keys):
                conditions.setdefault(key, {}).setdefault(str(parent), []).append(value)

    result = []
    for key, value in config.items():
        spec = types.get(key)
        # OK-Manager ends the project and its game itself, and some tasks refuse to run with this one on.
        if str(key).startswith('_') or key == 'Exit After Task' or isinstance(spec, dict) and spec.get('hidden'):
            continue
        default = defaults.get(key, value)
        kind = kind_of(spec, default)
        if kind is None:
            continue
        spec = spec if isinstance(spec, dict) else {}
        options = spec.get('options', spec.get('options_available'))
        about = descriptions.get(key)
        result.append({
            'key': str(key), 'label': label(key), 'about': label(about) if about else None, 'kind': kind,
            'value': value, 'default': default, 'min': spec.get('min'), 'max': spec.get('max'),
            'options': [{'key': option, 'label': label(option)} for option in options] if options is not None else None,
            'when': [{'key': parent, 'any': values} for parent, values in conditions.get(key, {}).items()] or None,
        })
    return result


def config_of(module):
    """Most projects have a `config`. Some build it when they start, from the window they look for."""
    config = getattr(module, 'config', None)
    if isinstance(config, dict):
        return config
    needed = [p.name for p in inspect.signature(module.build_config).parameters.values() if p.default is p.empty]
    return module.build_config(*[getattr(module, f'GAME_{name.upper()}', '') for name in needed])


def main(config_module, locale):
    answer, sys.stdout = sys.stdout, sys.stderr  # Whatever the project prints must not get into the answer.
    sys.path.insert(0, os.getcwd())
    from ok import og
    from ok.util.GlobalConfig import GlobalConfig
    from ok.util.config import Config
    Config.save_file = lambda self: None

    config = config_of(importlib.import_module(config_module))
    Config.config_folder = config.get('config_folder') or Config.config_folder
    app, executor = App(config, locale), Stand()
    og.app, og.config, og.executor = app, config, executor
    og.global_config = executor.global_config = app.global_config = GlobalConfig(config.get('global_configs'))

    found = []
    for trigger, entries in ((False, config.get('onetime_tasks')), (True, config.get('trigger_tasks'))):
        for module, name in entries or []:
            try:
                task = getattr(importlib.import_module(module), name)(executor=executor, app=app)
                task.load_config()
                if task.supported_languages and locale not in task.supported_languages:
                    continue
                found.append({
                    'id': name, 'trigger': trigger, 'name': app.tr(task.name), 'about': app.tr(task.description) or None,
                    'group': app.tr(task.group_name) or None, 'on': bool(task.config.get('_enabled')) if trigger else None,
                    'settings': settings_of(task.config, task.default_config, task.config_description, task.config_type, app)})
            except Exception as error:
                # It may run all the same; there is just nothing to say about it.
                print(f'{module}.{name}: {error!r}', file=sys.stderr)
                found.append({'id': name, 'trigger': trigger, 'name': name, 'settings': [], 'failed': True})
    for name, option in og.global_config.config_options.items():
        if name == 'Basic Options':  # How the project's own window behaves; no task looks at that.
            continue
        found.append({
            'id': name, 'general': True, 'name': app.tr(name), 'about': app.tr(option.description) or None,
            'settings': settings_of(og.global_config.configs[name], option.default_config, option.config_description, option.config_type, app)})
    answer.write(json.dumps({'folder': Config.config_folder, 'pages': found}, ensure_ascii=False, default=str))
    answer.flush()
    os._exit(0)  # Libraries of the project may have started threads of their own.


if __name__ == '__main__':
    main(*sys.argv[1:3])
