#!/usr/bin/env python3
"""Builds src/Budget/Assets/icons.txt.

Categories store the name of their icon in the database, and those names are
the Mac app's (SF Symbols), so a database can move between the two. Apple's
symbols may not be used on Windows; each name is drawn here with the closest
icon from Microsoft's Fluent UI System Icons (MIT).

    npm pack @fluentui/svg-icons && tar xzf fluentui-svg-icons-*.tgz
    python3 tools/make-icons.py package/icons
"""
import pathlib, re, sys

ICONS = """
cart.fill=cart basket.fill=building_shop fork.knife=food cup.and.saucer.fill=drink_coffee mug.fill=drink_beer
wineglass.fill=drink_wine takeoutbag.and.cup.and.straw.fill=drink_to_go birthday.cake.fill=food_cake carrot.fill=food_carrot
fish.fill=food_fish popcorn.fill=cookies waterbottle.fill=drink_bottle
house.fill=home building.2.fill=building_multiple bolt.fill=flash flame.fill=fire drop.fill=drop wifi=wifi_1 phone.fill=call tv.fill=tv
lightbulb.fill=lightbulb sofa.fill=couch bed.double.fill=bed washer.fill=washer hammer.fill=gavel wrench.and.screwdriver.fill=wrench_screwdriver
key.fill=key trash.fill=delete trash=delete leaf.fill=leaf_two
car.fill=vehicle_car_profile_ltr tram.fill=vehicle_subway bus.fill=vehicle_bus bicycle=vehicle_bicycle scooter=vehicle_motorcycle
fuelpump.fill=gas_pump airplane=airplane ferry.fill=vehicle_ship figure.walk=person_walking suitcase.fill=luggage map.fill=map
handbag.fill=shopping_bag_tag tshirt.fill=shirt shoe.fill=clothes_hanger gift.fill=gift tag.fill=tag tag=tag shippingbox.fill=box
sparkles=sparkle eyeglasses=glasses scissors=cut laptopcomputer=laptop iphone=phone headphones=headphones camera.fill=camera
cross.case.fill=briefcase_medical pills.fill=pill heart.fill=heart stethoscope=stethoscope bandage.fill=patch dumbbell.fill=dumbbell
figure.run=run figure.yoga=accessibility brain.head.profile=brain eye.fill=eye
film.fill=movies_and_tv music.note=music_note_1 ticket.fill=ticket_diagonal theatermasks.fill=emoji_multiple book.fill=book_open
books.vertical.fill=library paintpalette.fill=color gamecontroller.fill=games sportscourt.fill=sport soccerball=sport_soccer
tennis.racket=sport_basketball figure.skiing.downhill=weather_snowflake beach.umbrella.fill=beach tent.fill=tent puzzlepiece.fill=puzzle_piece
party.popper.fill=balloon
figure.2.and.child.holdinghands=people_team stroller.fill=people_community graduationcap.fill=hat_graduation backpack.fill=backpack
pawprint.fill=animal_paw_print dog.fill=animal_dog cat.fill=animal_cat teddybear.fill=teddy person.fill=person person.2.fill=people
banknote.fill=money creditcard.fill=payment chart.line.uptrend.xyaxis=data_trending
building.columns.fill=building_bank briefcase.fill=briefcase doc.text.fill=document_text shield.fill=shield umbrella.fill=umbrella
arrow.down.circle.fill=arrow_circle_down arrow.up.circle.fill=arrow_circle_up arrow.left.arrow.right=arrow_swap repeat=arrow_repeat_all
clock.fill=clock clock=clock calendar=calendar_ltr
globe=globe star.fill=star flag.fill=flag bell.fill=alert hand.thumbsup.fill=thumb_like questionmark.circle.fill=question_circle
arrow.clockwise=arrow_clockwise arrow.down=arrow_down arrow.down.left=arrow_down_left arrow.down.right=arrow_down_right
arrow.right.arrow.left=arrow_swap arrow.turn.down.right=arrow_turn_down_right arrow.up.right=arrow_up_right
calendar.badge.checkmark=calendar_checkmark calendar.badge.plus=calendar_add chart.bar.fill=data_bar_vertical chart.pie.fill=data_pie
checkmark=checkmark checkmark.circle.fill=checkmark_circle checkmark.seal.fill=checkmark_starburst
chevron.down=chevron_down chevron.left=chevron_left chevron.right=chevron_right chevron.up=chevron_up chevron.up.chevron.down=chevron_up_down
cpu.fill=developer_board ellipsis=more_horizontal equal.circle.fill=equal_circle exclamationmark.circle.fill=error_circle
exclamationmark.triangle.fill=warning eye.slash=eye_off eye.slash.circle=eye_off eye.slash.fill=eye_off gearshape.fill=settings
info.circle.fill=info link=link list.bullet=text_bullet_list lock.fill=lock_closed magnifyingglass=search minus.circle.fill=subtract_circle
pencil=edit plus=add questionmark=question scalemass.fill=scales target=target tray=mail_inbox xmark=dismiss xmark.circle.fill=dismiss_circle
arrow.down.doc=arrow_download arrow.up.doc=arrow_upload square.and.arrow.down=arrow_import square.and.arrow.up=arrow_export_up
doc.on.doc=copy folder.fill=folder_open arrow.up.forward.app=open
""".split()

def spaced(path):
    """Separates every number: WPF cannot read the run-together arc flags SVG allows."""
    out, i, command, count = [], 0, "", 0
    while i < len(path):
        c = path[i]
        if c.isalpha():
            command, count = c, 0
            out.append(c)
            i += 1
        elif c in " ,\n\t":
            i += 1
        else:
            if command.upper() == "A" and count % 7 in (3, 4):
                number = c
            else:
                number = re.match(r"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?", path[i:]).group()
            out.append(number)
            i += len(number)
            count += 1
    return " ".join(out)


root = pathlib.Path(sys.argv[1])
lines = []
for pair in ICONS:
    name, fluent = pair.split("=")
    for size in (20, 24, 16, 28, 32, 48):
        file = root / f"{fluent}_{size}_filled.svg"
        if file.exists():
            break
    else:
        sys.exit(f"{name}: no filled icon called {fluent}")
    svg = file.read_text()
    paths = re.findall(r'<path[^>]*? d="([^"]+)"', svg)
    assert paths, name
    lines.append(f"{name}|{size}|{' '.join(map(spaced, paths))}")
# Fluent's own bag reads as a suitcase this small.
lines.append("bag.fill|20|" + spaced("M5.2 6.5H14.8A1.5 1.5 0 0 1 16.3 7.9L17 15.9A2 2 0 0 1 15 18H5A2 2 0 0 1 3 15.9L3.7 7.9A1.5 1.5 0 0 1 5.2 6.5Z M6.8 6.5V5.2A3.2 3.2 0 0 1 13.2 5.2V6.5H11.7V5.2A1.7 1.7 0 0 0 8.3 5.2V6.5Z"))
out = pathlib.Path(__file__).parent.parent / "src/Budget/Assets/icons.txt"
out.write_text("\n".join(sorted(set(lines))) + "\n")
print(len(set(lines)), "icons,", out.stat().st_size // 1024, "KB")
