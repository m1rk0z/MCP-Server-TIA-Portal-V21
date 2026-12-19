# Genera i file di prova di test/plctext.ps1 (export SimaticML e sorgenti, versioni old e new).
import os
root = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'plctext')
IF = 'http://www.siemens.com/automation/Openness/SW/Interface/v5'

def doc(element, name, number, lang, sections, extra_attrs='', body='', layout='Optimized', comment='motore'):
    secs = ''.join('<Section Name="%s">%s</Section>' % (n, m) for n, m in sections)
    num = '<Number>%d</Number>' % number if number is not None else ''
    lng = '<ProgrammingLanguage>%s</ProgrammingLanguage>' % lang if lang else ''
    lay = '<MemoryLayout>%s</MemoryLayout>' % layout if layout else ''
    return ('<?xml version="1.0" encoding="utf-8"?>\n<Document>\n  <Engineering version="V19" />\n'
            '  <DocumentInfo><Created>2026-12-19T10:00:00.0000000Z</Created></DocumentInfo>\n'
            '  <%s ID="0">\n    <AttributeList>\n      <Interface><Sections xmlns="%s">%s</Sections></Interface>\n'
            '      %s%s<Name>%s</Name>%s%s\n    </AttributeList>\n    <ObjectList>\n'
            '      <MultilingualText ID="1" CompositionName="Comment"><ObjectList><MultilingualTextItem ID="2" CompositionName="Items">'
            '<AttributeList><Culture>it-IT</Culture><Text>%s</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText>\n'
            '      %s\n    </ObjectList>\n  </%s>\n</Document>\n') % (element, IF, secs, lay, extra_attrs, name, num, lng, comment, body, element)

def net(parts):
    return ('<SW.Blocks.CompileUnit ID="3" CompositionName="CompileUnits"><AttributeList><NetworkSource>'
            '<FlgNet xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v4"><Parts>%s</Parts><Wires /></FlgNet>'
            '</NetworkSource><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>') % parts

def gaccess(*comps):
    return '<Access Scope="GlobalVariable" UId="22"><Symbol>%s</Symbol></Access>' % ''.join('<Component Name="%s" />' % c for c in comps)

def call(name, kind, instance=None):
    inst = '<Instance Scope="GlobalVariable" UId="25"><Component Name="%s" /></Instance>' % instance if instance else ''
    return '<Call UId="24"><CallInfo Name="%s" BlockType="%s">%s</CallInfo></Call>' % (name, kind, inst)

M = lambda n, t, hmi=True: '<Member Name="%s" Datatype="%s">%s</Member>' % (n, t.replace('"', '&quot;'),
    '' if hmi else '<AttributeList><BooleanAttribute Name="ExternalAccessible" SystemDefined="true">false</BooleanAttribute></AttributeList>')

def files(version):
    v = {}
    fb_inputs = M('Start', 'Bool') + M('Cfg', '"UDT_Cfg"') + (M('Reset', 'Bool') if version == 'new' else '')
    v['FB_Motor.xml'] = doc('SW.Blocks.FB', 'FB_Motor', 1, 'LAD',
        [('Input', fb_inputs), ('Output', M('Run', 'Bool')), ('InOut', ''), ('Static', M('Count', 'Int', False)), ('Temp', ''), ('Constant', '')],
        body=net('<Access Scope="LocalVariable" UId="21"><Symbol><Component Name="Start" /></Symbol></Access>' + gaccess('DB_Data', 'Speed')))
    db_static = (M('Speed', 'Real') if version == 'old' else '') + M('Cfg', '"UDT_Cfg"') + M('Level', 'Real')
    v['DB_Data.xml'] = doc('SW.Blocks.GlobalDB', 'DB_Data', 10, 'DB', [('Static', db_static)])
    v['UDT_Cfg.xml'] = doc('SW.Types.PlcStruct', 'UDT_Cfg', None, None, [('None', M('MaxSpeed', 'Real') + M('Enabled', 'Bool'))],
        layout=None, comment='configurazione' if version == 'old' else 'configurazione motore')
    if version == 'old':
        v['FC_Line.xml'] = doc('SW.Blocks.FC', 'FC_Line', 2, 'LAD', [('Input', ''), ('Return', M('Ret_Val', 'Void'))],
            body=net(call('FB_Motor', 'FB', 'IDB_Motor1')))
    v['IDB_Motor1.xml'] = doc('SW.Blocks.InstanceDB', 'IDB_Motor1', 11, 'DB', [('Input', M('Start', 'Bool'))],
        extra_attrs='<InstanceOfName>FB_Motor</InstanceOfName>')
    v['OB1.xml'] = doc('SW.Blocks.OB', 'Main', 1, 'LAD', [('Input', M('Initial_Call', 'Bool'))],
        body=net(call('FC_Line', 'FC') + call('FC_Calc', 'FC')))
    v['Tags_IO.xml'] = ('<?xml version="1.0" encoding="utf-8"?>\n<Document>\n  <Engineering version="V19" />\n'
        '  <SW.Tags.PlcTagTable ID="0"><AttributeList><Name>Tags_IO</Name></AttributeList><ObjectList>'
        '<SW.Tags.PlcTag ID="1" CompositionName="Tags"><AttributeList><DataTypeName>Bool</DataTypeName><LogicalAddress>%I0.0</LogicalAddress>'
        '<Name>PB_Start</Name></AttributeList></SW.Tags.PlcTag></ObjectList></SW.Tags.PlcTagTable>\n</Document>\n')
    calc = 'IF "PB_Start" THEN\n  "DB_Data".Level := %s;\nEND_IF;\n' % ('1.0' if version == 'old' else '2.0')
    v['FC_Calc.scl'] = ('FUNCTION "FC_Calc" : Void\n{ S7_Optimized_Access := \'TRUE\' }\nVERSION : 0.%s\n'
        '   VAR_INPUT \n      Enable : Bool;   // abilita\n   END_VAR\n   VAR_TEMP \n      t : Int;\n   END_VAR\n\n'
        'BEGIN\n  (* calcolo *)\n%sEND_FUNCTION\n') % ('1' if version == 'old' else '2', calc)
    return v

for version in ('old', 'new'):
    d = os.path.join(root, version)
    os.makedirs(d, exist_ok=True)
    for name, text in files(version).items():
        with open(os.path.join(d, name), 'w', encoding='utf-8', newline='\n') as fh:
            fh.write(text)
# formato V13: SW.CodeBlock / SW.DataBlock, attributo HmiAccessible; DB di istanza e DB di un tipo in sorgente
v13 = os.path.join(root, 'v13')
os.makedirs(v13, exist_ok=True)
IF1 = 'http://www.siemens.com/automation/Openness/SW/Interface/v1'
def v13doc(element, attrs, sections):
    secs = ''.join('<Section Name="%s">%s</Section>' % s for s in sections)
    return ('<?xml version="1.0" encoding="utf-8"?>\n<Document>\n  <DocumentInfo><Created>2026-12-03T17:38:29Z</Created></DocumentInfo>\n'
            '  <%s ID="0">\n    <AttributeList>\n      <Interface><Sections xmlns="%s">%s</Sections></Interface>\n      %s\n'
            '    </AttributeList>\n  </%s>\n</Document>\n') % (element, IF1, secs, attrs, element)
hm = '<AttributeList><BooleanAttribute Name="HmiAccessible" SystemDefined="true">false</BooleanAttribute></AttributeList>'
v13files = {
  'FB7_Valve.xml': v13doc('SW.CodeBlock', '<MemoryLayout>Standard</MemoryLayout><Name>Valve</Name><Number>7</Number><ProgrammingLanguage>SCL</ProgrammingLanguage><Type>FB</Type>',
      [('Input', '<Member Name="Open" Datatype="Bool" /><Member Name="Hidden" Datatype="Bool">%s</Member>' % hm)]),
  'DB70_Valve_1.xml': v13doc('SW.DataBlock', '<DatablockType>IDBofFB</DatablockType><InstanceOfName>Valve</InstanceOfName><Name>Valve_1</Name><Number>70</Number><ProgrammingLanguage>DB</ProgrammingLanguage><Type>DB</Type>',
      [('Input', '<Member Name="Open" Datatype="Bool" />')]),
  'DB71_Shared.xml': v13doc('SW.DataBlock', '<DatablockType>SharedDB</DatablockType><Name>Shared</Name><Number>71</Number><ProgrammingLanguage>DB</ProgrammingLanguage><Type>DB</Type>',
      [('Static', '<Member Name="Level" Datatype="Real" />')]),
  'DB72_Valve_2.db': 'DATA_BLOCK "Valve_2"\n{ S7_Optimized_Access := \'FALSE\' }\nVERSION : 0.0\n"Valve"\n\nBEGIN\n   Open := FALSE;\n\nEND_DATA_BLOCK\n',
  'DB73_Recipe.db': 'DATA_BLOCK "Recipe"\n{ S7_Optimized_Access := \'TRUE\' }\nVERSION : 0.1\n"UDT_Recipe"\n\nBEGIN\n\nEND_DATA_BLOCK\n',
  'UDT_Recipe.udt': 'TYPE "UDT_Recipe"\nVERSION : 0.1\n   STRUCT\n      Speed : Real;\n   END_STRUCT;\n\nEND_TYPE\n',
}
for name, text in v13files.items():
    with open(os.path.join(v13, name), 'w', encoding='utf-8', newline='\n') as fh:
        fh.write(text)
print('ok')
