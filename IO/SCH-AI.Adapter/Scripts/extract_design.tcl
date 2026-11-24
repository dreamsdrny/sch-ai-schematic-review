# SCH-AI Capture extraction adapter.
# This script only reads design facts. It does not modify the source design.

package require json::write
json::write indented 0

set gDsn ""
set gOut ""
set gDll ""
set gCadence ""

for {set i 0} {$i < [llength $argv]} {incr i} {
    set arg [lindex $argv $i]
    switch -- $arg {
        --dsn {
            incr i
            set gDsn [lindex $argv $i]
        }
        --out {
            incr i
            set gOut [lindex $argv $i]
        }
        --dll {
            incr i
            set gDll [lindex $argv $i]
        }
        --cadence {
            incr i
            set gCadence [lindex $argv $i]
        }
        default {
            puts stderr "Unknown argument: $arg"
            exit 2
        }
    }
}

if {$gDll eq "" && $gCadence ne ""} {
    set gDll [file join $gCadence tools bin orDb_Dll_Tcl64.dll]
}

if {$gDsn eq "" || $gOut eq "" || $gDll eq ""} {
    puts stderr "Usage: tclsh extract_design.tcl --dsn <file.dsn> --out <dir> --dll <orDb_Dll_Tcl64.dll>"
    exit 2
}

if {![file exists $gDsn]} {
    puts stderr "Design file not found: $gDsn"
    exit 2
}

if {[catch {load [file normalize $gDll] DboTclWriteBasic} loadError]} {
    puts stderr "Unable to load Capture Tcl database: $loadError"
    exit 2
}

file mkdir $gOut

set gDesignFile [open [file join $gOut design.json] w]
set gPagesFile [open [file join $gOut pages.jsonl] w]
set gComponentsFile [open [file join $gOut components.jsonl] w]
set gPinsFile [open [file join $gOut pins.jsonl] w]
set gNetsFile [open [file join $gOut nets.jsonl] w]
set gErrorsFile [open [file join $gOut errors.jsonl] w]
set gAnnotationsFile [open [file join $gOut annotations.jsonl] w]
fconfigure $gDesignFile -encoding utf-8
fconfigure $gPagesFile -encoding utf-8
fconfigure $gComponentsFile -encoding utf-8
fconfigure $gPinsFile -encoding utf-8
fconfigure $gNetsFile -encoding utf-8
fconfigure $gErrorsFile -encoding utf-8
fconfigure $gAnnotationsFile -encoding utf-8

set gNull "NULL"
set gStatus [DboState]
set gPageCount 0
set gComponentCount 0
set gPinCount 0
set gNetCount 0

proc jstr {value} {
    return [json::write string $value]
}

proc jbool {value} {
    if {$value} {
        return true
    }
    return false
}

proc write_json_line {channel value} {
    puts $channel $value
    flush $channel
}

proc get_string {object method} {
    set value [DboTclHelper_sMakeCString]
    if {[catch {$object $method $value} error]} {
        return ""
    }
    return [DboTclHelper_sGetConstCharPtr $value]
}

proc get_effective_prop {object name} {
    set propName [DboTclHelper_sMakeCString $name]
    set propValue [DboTclHelper_sMakeCString]
    if {[catch {$object GetEffectivePropStringValue $propName $propValue} error]} {
        return ""
    }
    return [DboTclHelper_sGetConstCharPtr $propValue]
}

proc get_point_x {object} {
    if {[catch {set point [$object GetLocation $::gStatus]} error]} {
        return 0
    }
    if {$point eq $::gNull} {
        return 0
    }
    return [DboTclHelper_sGetCPointX $point]
}

proc get_point_y {object} {
    if {[catch {set point [$object GetLocation $::gStatus]} error]} {
        return 0
    }
    if {$point eq $::gNull} {
        return 0
    }
    return [DboTclHelper_sGetCPointY $point]
}

proc get_occurrence_path {object rootOccurrence} {
    if {$rootOccurrence eq $::gNull} {
        return ""
    }

    if {[catch {set occurrence [$object GetObjectOccurrence $rootOccurrence]} error]} {
        return ""
    }
    if {$occurrence eq $::gNull} {
        return ""
    }

    if {[catch {set instOccurrence [DboOccurrenceToDboInstOccurrence $occurrence]} error]} {
        return ""
    }
    if {$instOccurrence eq $::gNull} {
        return ""
    }

    set path [DboTclHelper_sMakeCString]
    if {[catch {$instOccurrence GetPathName $path} error]} {
        return ""
    }
    return [DboTclHelper_sGetConstCharPtr $path]
}

proc get_net_aliases {net} {
    set aliases [list]
    if {[catch {
        DboNetAliasesIter aliasIter $net
        set aliasName [DboTclHelper_sMakeCString]
        set aliasStatus [aliasIter NextAlias $aliasName]
        while {[$aliasStatus OK] == 1} {
            set text [DboTclHelper_sGetConstCharPtr $aliasName]
            if {$text ne ""} {
                lappend aliases $text
            }
            set aliasStatus [aliasIter NextAlias $aliasName]
        }
    } error]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "alias"] \
            net [jstr $net] \
            message [jstr $error]]
    }
    return $aliases
}

proc get_object_properties {object} {
    set pairs [list]
    if {[catch {
        set propIter [$object NewEffectivePropsIter $::gStatus]
        set propName [DboTclHelper_sMakeCString]
        set propValue [DboTclHelper_sMakeCString]
        set propType [DboTclHelper_sMakeDboValueType]
        set propEditable [DboTclHelper_sMakeInt]
        set propStatus [$propIter NextEffectiveProp $propName $propValue $propType $propEditable]
        while {[$propStatus OK] == 1} {
            set name [DboTclHelper_sGetConstCharPtr $propName]
            set text [DboTclHelper_sGetConstCharPtr $propValue]
            if {$name ne ""} {
                lappend pairs $name [jstr $text]
            }
            set propStatus [$propIter NextEffectiveProp $propName $propValue $propType $propEditable]
        }
    } error]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "properties"] \
            object [jstr $object] \
            message [jstr $error]]
    }
    return [json::write object {*}$pairs]
}

proc get_net_members {net pageName} {
    set members [list]
    if {[catch {
        DboNetPortInstsIter portIter $net $::IterDefs_ALL
        set port [portIter NextPortInst $::gStatus]
        while {$port ne $::gNull} {
            set owner [$port GetOwner]
            set refDes ""
            if {$owner ne $::gNull} {
                set refDes [get_string $owner GetReference]
            }

            set pinNumber [get_string $port GetPinNumber]
            set pinName [get_string $port GetPinName]
            set pinTypeCode 0
            catch {set pinTypeCode [$port GetPinType $::gStatus]}
            set isNoConnect 0
            catch {set isNoConnect [$port GetIsNoConnect $::gStatus]}

            set ownerPath [get_occurrence_path $owner $::gRootOccurrence]
            set member [json::write object \
                componentKey [jstr "$pageName|$refDes|$ownerPath"] \
                refDes [jstr $refDes] \
                pinNumber [jstr $pinNumber] \
                pinName [jstr $pinName] \
                pinTypeCode $pinTypeCode \
                pinType [jstr "TYPE_$pinTypeCode"] \
                isNoConnect [jbool $isNoConnect] \
                page [jstr $pageName]]
            lappend members $member
            set port [portIter NextPortInst $::gStatus]
        }
    } error]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "net-member"] \
            net [jstr $net] \
            message [jstr $error]]
    }
    return $members
}

proc is_power_net {name} {
    return [regexp -nocase {(VCC|VDD|VSS|GND|VBAT|VDDA|VDDIO|VIN|PWR|POWER|AGND|DGND|PGND|(^|[^0-9])3V3([^0-9]|$)|(^|[^0-9])5V([^0-9]|$)|(^|[^0-9])1V8([^0-9]|$)|(^|[^0-9])12V([^0-9]|$)|(^|[^0-9])24V([^0-9]|$))} $name]
}

proc is_ground_net {name} {
    return [regexp -nocase {(GND|VSS|AGND|DGND|PGND|EARTH)} $name]
}

proc process_page {page pageNumber} {
    set pageName [get_string $page GetName]
    # Read comment text using the same Dbo interfaces as Cadence capFindAndReplace.
    # Do not call SetText/MarkModified or associate a note by proximity alone.
    if {[catch {
        set commentIter [$page NewCommentGraphicsIter $::gStatus]
        set graphic [$commentIter NextCommentGraphic $::gStatus]
        while {$graphic ne $::gNull} {
            set comment [DboGraphicInstanceToDboGraphicCommentTextInst $graphic]
            if {$comment ne $::gNull} {
                set definition [$comment GetDboCommentText]
                if {$definition ne $::gNull} {
                    set text [get_string $definition GetText]
                    if {$text ne ""} {
                        write_json_line $::gAnnotationsFile [json::write object \
                            text [jstr $text] page [jstr $pageName] source [jstr "cadence-comment"] \
                            evidence [jstr "Capture comment text; net name association required"]]
                    }
                }
            }
            set graphic [$commentIter NextCommentGraphic $::gStatus]
        }
        delete_DboPageCommentGraphicsIter $commentIter
    } commentError]} {
        write_json_line $::gErrorsFile [json::write object kind [jstr "annotation"] page [jstr $pageName] message [jstr $commentError]]
    }
    set partCount 0
    set wireCount 0
    set pageNetCount 0
    catch {set partCount [$page GetPartInstCount $::gStatus]}
    catch {set wireCount [$page GetWireCount $::gStatus]}
    catch {set pageNetCount [$page GetNetCount $::gStatus]}

    write_json_line $::gPagesFile [json::write object \
        pageKey [jstr $pageName] \
        name [jstr $pageName] \
        number $pageNumber \
        partCount $partCount \
        wireCount $wireCount \
        netCount $pageNetCount]

    set partIter [$page NewPartInstsIter $::gStatus]
    set part [$partIter NextPartInst $::gStatus]
    while {$part ne $::gNull} {
        incr ::gComponentCount
        set refDes [get_string $part GetReference]
        set value [get_string $part GetPartValue]
        set partNumber [get_effective_prop $part "Part Number"]
        if {$partNumber eq ""} {
            set partNumber [get_effective_prop $part "MPN"]
        }
        if {$partNumber eq ""} {
            set partNumber [get_effective_prop $part "IPN"]
        }

        set footprint [get_effective_prop $part "PCB Footprint"]
        set description [get_effective_prop $part "Description"]
        set partType [get_effective_prop $part "Part Type"]
        set sourceLibrary [get_effective_prop $part "Source Library"]
        set sourcePart [get_effective_prop $part "Source Part"]
        set occurrencePath [get_occurrence_path $part $::gRootOccurrence]

        set properties [dict create]
        if {[catch {
            set propIter [$part NewEffectivePropsIter $::gStatus]
            set propName [DboTclHelper_sMakeCString]
            set propValue [DboTclHelper_sMakeCString]
            set propType [DboTclHelper_sMakeDboValueType]
            set propEditable [DboTclHelper_sMakeInt]
            set propStatus [$propIter NextEffectiveProp $propName $propValue $propType $propEditable]
            while {[$propStatus OK] == 1} {
                set name [DboTclHelper_sGetConstCharPtr $propName]
                set text [DboTclHelper_sGetConstCharPtr $propValue]
                if {$name ne ""} {
                    dict set properties $name $text
                }
                set propStatus [$propIter NextEffectiveProp $propName $propValue $propType $propEditable]
            }
        } error]} {
            write_json_line $::gErrorsFile [json::write object \
                kind [jstr "properties"] \
                component [jstr $refDes] \
                message [jstr $error]]
        }

        set propPairs [list]
        dict for {name text} $properties {
            lappend propPairs $name [jstr $text]
        }
        set propertiesJson [json::write object {*}$propPairs]

        set pinCount 0
        catch {set pinCount [$part GetPinCount $::gStatus]}
        set rotation 0
        catch {set rotation [$part GetRotation $::gStatus]}
        set mirror 0
        catch {set mirror [$part GetMirror $::gStatus]}

        set isIc 0
        if {$pinCount >= 8 && [regexp -nocase {^(U|IC|SOC|MCU|DSP|FPGA|CPU|ASIC)} $refDes]} {
            set isIc 1
        }

        set componentKey "$pageName|$refDes|$occurrencePath"
        write_json_line $::gComponentsFile [json::write object \
            componentKey [jstr $componentKey] \
            refDes [jstr $refDes] \
            value [jstr $value] \
            partNumber [jstr $partNumber] \
            footprint [jstr $footprint] \
            description [jstr $description] \
            partType [jstr $partType] \
            sourceLibrary [jstr $sourceLibrary] \
            sourcePart [jstr $sourcePart] \
            page [jstr $pageName] \
            occurrencePath [jstr $occurrencePath] \
            pinCount $pinCount \
            isIc [jbool $isIc] \
            locationX [get_point_x $part] \
            locationY [get_point_y $part] \
            rotation $rotation \
            mirrored [jbool $mirror] \
            properties $propertiesJson]

        for {set pinIndex 0} {$pinIndex < $pinCount} {incr pinIndex} {
            if {[catch {
                set pin [$part GetPin $pinIndex $::gStatus]
                if {$pin eq $::gNull} {
                    continue
                }

                incr ::gPinCount
                set pinNumber [get_string $pin GetPinNumber]
                set pinName [get_string $pin GetPinName]
                set pinTypeCode 0
                catch {set pinTypeCode [$pin GetPinType $::gStatus]}
                set isNoConnect 0
                catch {set isNoConnect [$pin GetIsNoConnect $::gStatus]}

                set netKey ""
                set netName ""
                set net [$pin GetNet $::gStatus]
                if {$net ne $::gNull} {
                    set netId [$net GetId $::gStatus]
                    set netKey "net_$netId"
                    set netName [get_string $net GetNetName]
                    if {$netName eq ""} {
                        set netName [get_string $net GetName]
                    }
                    if {$netName eq ""} {
                        set netName $netKey
                    }
                }

                write_json_line $::gPinsFile [json::write object \
                    pinKey [jstr "$componentKey|$pinNumber|$pinName|$pinIndex"] \
                    componentKey [jstr $componentKey] \
                    refDes [jstr $refDes] \
                    page [jstr $pageName] \
                    pinIndex $pinIndex \
                    pinNumber [jstr $pinNumber] \
                    pinName [jstr $pinName] \
                    pinTypeCode $pinTypeCode \
                    pinType [jstr "TYPE_$pinTypeCode"] \
                    netKey [jstr $netKey] \
                    netName [jstr $netName] \
                    isNoConnect [jbool $isNoConnect]]
            } error]} {
                write_json_line $::gErrorsFile [json::write object \
                    kind [jstr "pin"] \
                    component [jstr $refDes] \
                    pinIndex $pinIndex \
                    message [jstr $error]]
            }
        }

        set part [$partIter NextPartInst $::gStatus]
    }
    delete_DboPagePartInstsIter $partIter

    if {[catch {
        DboPageNetsIter netIter $page $::IterDefs_ALL
        set net [netIter NextNet $::gStatus]
        while {$net ne $::gNull} {
            incr ::gNetCount
            set netId [$net GetId $::gStatus]
            set netKey "net_$netId"
            set name [get_string $net GetName]
            set netName [get_string $net GetNetName]
            set displayName $netName
            if {$displayName eq ""} {
                set displayName $name
            }
            if {$displayName eq ""} {
                set displayName $netKey
            }

            set aliases [get_net_aliases $net]
            set aliasJson [list]
            foreach alias $aliases {
                lappend aliasJson [jstr $alias]
            }

            set members [get_net_members $net $pageName]
            set power [is_power_net $displayName]
            set ground [is_ground_net $displayName]
            set propertiesJson [get_object_properties $net]

            write_json_line $::gNetsFile [json::write object \
                netKey [jstr $netKey] \
                sourceNetId $netId \
                name [jstr $name] \
                netName [jstr $netName] \
                displayName [jstr $displayName] \
                page [jstr $pageName] \
                aliases [json::write array {*}$aliasJson] \
                properties $propertiesJson \
                isPower [jbool $power] \
                isGround [jbool $ground] \
                pinCount [llength $members] \
                members [json::write array {*}$members]]

            set net [netIter NextNet $::gStatus]
        }
    } error]} {
        write_json_line $::gErrorsFile [json::write object \
            kind [jstr "net"] \
            page [jstr $pageName] \
            message [jstr $error]]
    }
}

if {[catch {
    set session [DboTclHelper_sCreateSession]
    set designPath [DboTclHelper_sMakeCString $gDsn]
    set design [$session GetDesignAndSchematics $designPath $gStatus]
} openError]} {
    puts stderr "Unable to open design: $openError"
    close $gDesignFile
    close $gPagesFile
    close $gComponentsFile
    close $gPinsFile
    close $gNetsFile
    close $gErrorsFile
    close $gAnnotationsFile
    exit 3
}

if {$design eq $gNull} {
    puts stderr "Design object is NULL: $gDsn"
    close $gDesignFile
    close $gPagesFile
    close $gComponentsFile
    close $gPinsFile
    close $gNetsFile
    close $gErrorsFile
    close $gAnnotationsFile
    exit 3
}

set designName [get_string $design GetName]
set gRootOccurrence $gNull
catch {set gRootOccurrence [$design GetRootOccurrence $gStatus]}

puts "DESIGN: $designName"
puts "SOURCE: $gDsn"

set viewIter [$design NewViewsIter $gStatus $::IterDefs_SCHEMATICS]
set view [$viewIter NextView $gStatus]
while {$view ne $gNull} {
    set schematic [DboViewToDboSchematic $view]
    set schematicName [get_string $schematic GetName]
    set pageIter [$schematic NewPagesIter $gStatus]
    set page [$pageIter NextPage $gStatus]
    set pageNumber 0
    while {$page ne $gNull} {
        incr pageNumber
        incr gPageCount
        if {[catch {
            process_page $page $pageNumber
        } pageError]} {
            write_json_line $gErrorsFile [json::write object \
                kind [jstr "page"] \
                pageNumber $pageNumber \
                message [jstr $pageError]]
        }
        set page [$pageIter NextPage $gStatus]
    }
    delete_DboSchematicPagesIter $pageIter
    set view [$viewIter NextView $gStatus]
}
delete_DboLibViewsIter $viewIter

write_json_line $gDesignFile [json::write object \
    schemaVersion [jstr "sch-data/raw/1.0"] \
    name [jstr $designName] \
    sourceFile [jstr $gDsn] \
    cadenceVersion [jstr "17.4"] \
    generatedAt [jstr [clock format [clock seconds] -format "%Y-%m-%dT%H:%M:%S%z"]] \
    pageCount $gPageCount \
    componentCount $gComponentCount \
    pinCount $gPinCount \
    netCount $gNetCount]

set summaryFile [open [file join $gOut summary.json] w]
write_json_line $summaryFile [json::write object \
    pageCount $gPageCount \
    componentCount $gComponentCount \
    pinCount $gPinCount \
    netCount $gNetCount]
close $summaryFile

puts "COUNTS: pages=$gPageCount components=$gComponentCount pins=$gPinCount nets=$gNetCount"
puts "DONE"

close $gDesignFile
close $gPagesFile
close $gComponentsFile
close $gPinsFile
close $gNetsFile
close $gErrorsFile
close $gAnnotationsFile

DboTclHelper_sReleaseAllCreatedPtrs
exit 0
